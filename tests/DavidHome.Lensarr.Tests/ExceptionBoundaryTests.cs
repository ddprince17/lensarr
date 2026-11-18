using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class ExceptionBoundaryTests
{
    [TestMethod]
    public async Task UnexpectedConnectorFailurePropagatesAndReleasesSynchronization()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        await fixture.SeedAsync(fixture.Movie("plex"));
        var failure = new InvalidOperationException("Adapter defect");
        fixture.Plex.ReadFailure = failure;

        var actual = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => fixture.Sync.RefreshAsync());

        Assert.AreSame(failure, actual);
        Assert.IsFalse(fixture.Sync.Running);
        Assert.IsNull((await fixture.Store.ReadAsync<Connection>("plex"))!.Error);
        Assert.AreEqual(1, (await fixture.Catalog.ReadAsync()).Titles.Length);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var lease = await fixture.Gate.EnterAsync(cancellation.Token);
    }

    [TestMethod]
    public async Task ImportPersistenceFailureIsNotReportedAsAProviderFailure()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var connection = fixture.Connection("plex");
        await fixture.Store.WriteAsync(connection);
        var original = fixture.Movie("plex");
        await fixture.SeedAsync(original);
        fixture.Plex.Snapshot = new ConnectorSnapshot { CatalogComplete = true, Items = [original with { Title = "Changed" }] };
        var failure = new IOException("Storage unavailable");
        var store = new FaultingReportingStore(fixture.Store) { CommitFailure = failure };
        var sync = new SyncService(store, new CatalogService(store), fixture.Gate, [fixture.Plex], new(false), new(), fixture.History, NullLogger<SyncService>.Instance, FakeExceptionDiagnostics.Instance);

        var actual = await Assert.ThrowsExceptionAsync<IOException>(() => sync.RefreshAsync());

        Assert.AreSame(failure, actual);
        Assert.IsFalse(sync.Running);
        var persisted = (await fixture.Store.ReadAsync<Connection>("plex"))!;
        Assert.IsNull(persisted.Error);
        Assert.AreEqual(connection.LastSuccessfulSync, persisted.LastSuccessfulSync);
        Assert.AreEqual(original.Title, (await fixture.Store.ReadAsync<SourceItem>(original.Id))!.Title);
    }

    [TestMethod]
    public async Task NormalizationDefectsPropagateWithoutReplacingTheSnapshot()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        await fixture.SeedAsync(fixture.Movie("plex"));
        var user = new ExternalUser { Id = "duplicate", ConnectionId = "plex", ExternalId = "user" };
        fixture.Plex.Snapshot = new ConnectorSnapshot { CatalogComplete = true, Users = [user, user] };

        await Assert.ThrowsExceptionAsync<ArgumentException>(() => fixture.Sync.RefreshAsync());

        Assert.IsNull((await fixture.Store.ReadAsync<Connection>("plex"))!.Error);
        Assert.AreEqual(1, (await fixture.Catalog.ReadAsync()).Titles.Length);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<ExternalUser>()).Length);
        Assert.IsFalse(fixture.Sync.Running);
    }

    [TestMethod]
    public async Task ProviderTimeoutPreservesTheSnapshotAndReportsConnectionHealth()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        await fixture.SeedAsync(fixture.Movie("plex"));
        fixture.Plex.ReadFailure = new OperationCanceledException("Provider timeout");

        await fixture.Sync.RefreshAsync();

        Assert.IsNotNull((await fixture.Store.ReadAsync<Connection>("plex"))!.Error);
        Assert.AreEqual(1, (await fixture.Catalog.ReadAsync()).Titles.Length);
        Assert.IsFalse(fixture.Sync.Running);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task FailedObservationsRetainSessionsAndOnlyRecoverExpectedFailures(bool unexpected)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        await fixture.Store.WriteAsync(new SessionSample { Id = "active", ConnectionId = "plex", ActiveSeconds = 120 });
        fixture.Plex.ObservationFailure = unexpected ? new InvalidOperationException("Adapter defect") : new HttpRequestException("Server unavailable");

        if (unexpected)
        {
            await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => fixture.Sync.SampleAsync(default));
        }
        else
        {
            await fixture.Sync.SampleAsync(default);
            StringAssert.Contains(fixture.SamplingLogger.Messages.Single(), "plex");
            StringAssert.Contains(fixture.SamplingLogger.Exceptions.Single()!.ToString(), "Server unavailable");
        }

        Assert.AreEqual(120d, (await fixture.Store.ReadAsync<SessionSample>("active"))!.ActiveSeconds);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<PlayEvent>()).Length);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task InterruptedDeletionPersistsUncertaintyAndStopsRemainingTargets(bool cancelled)
    {
        await using var fixture = new TestFixture();
        var batch = await ApproveTwoMoviesAsync(fixture);
        using var cancellation = new CancellationTokenSource();
        fixture.Plex.Delete = ct =>
        {
            if (cancelled)
            {
                cancellation.Cancel();
                return Task.FromCanceled(ct);
            }
            return Task.FromException(new InvalidOperationException("Unexpected deletion defect"));
        };

        if (cancelled)
        {
            await Assert.ThrowsExceptionAsync<TaskCanceledException>(() => fixture.ExecuteReviewedAsync(batch.Id, "admin", cancellation.Token));
        }
        else
        {
            await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => fixture.ExecuteReviewedAsync(batch.Id, "admin", default));
        }

        var completed = (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!;
        Assert.AreEqual(BatchStatus.Completed, completed.Status);
        Assert.AreEqual(1, completed.Targets.Count(x => x.Status == TargetStatus.Uncertain && x.AttemptedAt is not null));
        Assert.AreEqual(1, completed.Targets.Count(x => x.Status == TargetStatus.Skipped && x.AttemptedAt is null));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.ExecuteReviewedAsync(batch.Id, "admin", default));
        Assert.AreEqual(1, fixture.Plex.Deletes);
    }

    [TestMethod]
    public async Task DeletionEvidencePersistenceFailurePropagatesBeforeDeletingFiles()
    {
        await using var fixture = new TestFixture();
        var batch = await ApproveTwoMoviesAsync(fixture);
        await fixture.PrepareExecutionAsync(batch.Id);
        var failure = new IOException("Evidence storage failed");
        var store = new FaultingReportingStore(fixture.Store) { CommitFailure = failure, FailureOnCommit = 3 };
        var catalog = new CatalogService(store);
        var runtime = new ReportingRuntime(false);
        var sync = new SyncService(store, catalog, fixture.Gate, [fixture.Plex], runtime, new(), fixture.History, NullLogger<SyncService>.Instance, FakeExceptionDiagnostics.Instance);
        var cleanup = new CleanupService(store, catalog, fixture.Analytics, sync, fixture.Gate, runtime, NullLogger<CleanupService>.Instance, FakeExceptionDiagnostics.Instance, fixture.Coordinator, fixture.Clock, fixture.CleanupReviews, fixture.Ownership);

        var actual = await Assert.ThrowsExceptionAsync<IOException>(() => cleanup.ExecuteAsync(batch.Id, "admin", default));

        Assert.AreSame(failure, actual);
        Assert.AreEqual(0, fixture.Plex.Deletes);
        var completed = (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!;
        Assert.AreEqual(BatchStatus.Completed, completed.Status);
        Assert.AreEqual(1, completed.Targets.Count(x => x.Status == TargetStatus.Failed));
        Assert.AreEqual(1, completed.Targets.Count(x => x.Status == TargetStatus.Skipped));
        Assert.IsNull((await fixture.Store.ReadAsync<Connection>("plex"))!.Error);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task InterruptedSendPersistsUncertaintyAndPropagatesTheFailure(bool cancelled)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1, secondRecipient: false);
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        var prepared = (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single();
        using var cancellation = new CancellationTokenSource();
        fixture.Sender.Send = ct =>
        {
            if (cancelled)
            {
                cancellation.Cancel();
                return Task.FromCanceled(ct);
            }
            return Task.FromException(new InvalidOperationException("Unexpected sender defect"));
        };

        if (cancelled)
        {
            await Assert.ThrowsExceptionAsync<TaskCanceledException>(() => fixture.Reports.SendQueuedAsync(cancellation.Token));
        }
        else
        {
            await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => fixture.Reports.SendQueuedAsync(default));
        }

        await fixture.Reports.SendQueuedAsync(default);
        Assert.AreEqual(DeliveryStatus.Uncertain, (await fixture.Store.ReadAsync<ReportDelivery>(prepared.Id))!.Status);
        Assert.AreEqual(1, fixture.Sender.Calls);
        var uncertain = (await fixture.Store.ReadAsync<ReportDelivery>(prepared.Id))!;
        Assert.AreEqual(1, uncertain.SmtpAttemptCount);
        Assert.IsNotNull(uncertain.SmtpClaimId);
        Assert.AreEqual(prepared.NoticeContentCiphertext, uncertain.NoticeContentCiphertext);
        Assert.AreEqual(prepared.PublicNoticeGrantId, uncertain.PublicNoticeGrantId);
        Assert.IsNull((await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.NoticesCompletedAt);
    }

    private static async Task<CleanupBatch> ApproveTwoMoviesAsync(TestFixture fixture)
    {
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        var items = new[] { fixture.Movie("plex"), fixture.Movie("plex", "2", "456") with
            { Title = "Another film", Files = [new("/movies/another/movie.mkv", 1000)] } };
        await fixture.SeedAsync(items);
        fixture.Plex.Snapshot = new ConnectorSnapshot { CatalogComplete = true, Items = [.. items] };
        fixture.Plex.Verified = items;
        var keys = (await fixture.Catalog.ReadAsync()).Titles.Select(x => x.Key).ToArray();
        var batch = await fixture.Cleanup.CreateAsync("Exception review", new()
        {
            IncludeNeverPlayed = true
        }, keys, "admin", default);
        await fixture.Workflow.StartNoticesAsync(batch.Id, "admin", default);
        await fixture.Workflow.ConfirmNoticesAsync(batch.Id, "admin", default);
        return batch;
    }
}
