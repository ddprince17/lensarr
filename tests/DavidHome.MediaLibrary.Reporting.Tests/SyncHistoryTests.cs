using System.Net;
using System.Text.Json;
using DavidHome.MediaLibrary.Reporting.Models;
using DavidHome.MediaLibrary.Reporting.Core;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class SyncHistoryTests
{
    [TestMethod]
    public async Task SuccessfulRepeatedImportsRecordProcessedCountsWithoutDuplicatingPlaybackOrPeople()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        var movie = fixture.Movie("plex");
        fixture.Plex.Snapshot = new ConnectorSnapshot
        {
            CatalogComplete = true,
            Items = [movie],
            Users = [new ExternalUser { Id = Identity.For("plex", "u1"), ConnectionId = "plex", ExternalId = "u1", Name = "Alex" }],
            Events = [new PlayEvent { Id = "play-1", ConnectionId = "plex", MediaServerConnectionId = "plex", ExternalItemId = movie.ExternalId,
                ExternalUserId = "u1", StartedAt = fixture.Now, ActiveSeconds = 180, Evidence = EvidenceKind.DetailedSession }],
            Warnings = ["Fixture coverage warning"]
        };

        await fixture.Sync.RefreshAsync(default, "admin", "manual");
        var first = (await fixture.Store.ReadAllAsync<SyncRun>()).Single();
        await fixture.Sync.RefreshAsync(default, "scheduler", "scheduled");
        var second = (await fixture.Store.ReadAllAsync<SyncRun>()).Single(run => run.Id != first.Id);

        Assert.AreEqual(SyncRunStatus.Succeeded, first.Status);
        Assert.AreEqual(SyncRunStage.Completed, first.Stage);
        Assert.AreEqual("manual", first.Trigger);
        Assert.AreEqual("admin", first.RequestedBy);
        Assert.IsNotNull(first.StartedAt);
        Assert.IsTrue(first.FinishedAt >= first.StartedAt);
        Assert.AreEqual(1, first.Counts.Movies);
        Assert.AreEqual(1, first.Counts.NewItems);
        Assert.AreEqual(1, first.Counts.NewPeople);
        Assert.AreEqual("Alex", first.People.Single().Name);
        Assert.AreEqual(movie.Title, first.Titles.Single().Title);
        Assert.IsTrue(first.Titles.Single().IsNew);
        Assert.AreEqual("scheduled", second.Trigger);
        Assert.AreEqual(0, second.Counts.NewItems);
        Assert.AreEqual(0, second.Counts.NewPeople);
        Assert.AreEqual(1, second.Counts.PlaybackRecords);
        Assert.IsFalse(second.Titles.Single().IsNew);
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<PlayEvent>()).Length);
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<Person>()).Length);
        var diagnostic = JsonSerializer.Serialize(first, ModelJson.Options);
        Assert.IsFalse(diagnostic.Contains("/movies/"));
        Assert.IsFalse(diagnostic.Contains("secret", StringComparison.OrdinalIgnoreCase));
    }

    [DataTestMethod]
    [DataRow(401, "authentication")]
    [DataRow(403, "authentication")]
    [DataRow(404, "endpoint")]
    [DataRow(429, "rate-limit")]
    [DataRow(503, "provider-unavailable")]
    public async Task KnownHttpFailuresKeepThePreviousSnapshotAndOfferSpecificRemediation(int status, string category)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var connection = fixture.Connection("plex");
        await fixture.Store.WriteAsync(connection);
        await fixture.SeedAsync(fixture.Movie("plex"));
        fixture.Plex.ReadFailure = new ProviderHttpException((HttpStatusCode)status);

        await fixture.Sync.RefreshAsync();

        var run = (await fixture.Store.ReadAllAsync<SyncRun>()).Single();
        Assert.AreEqual(SyncRunStatus.Failed, run.Status);
        Assert.AreEqual(SyncRunStage.Reading, run.Stage);
        Assert.AreEqual(category, run.ErrorCode);
        StringAssert.Contains(run.TechnicalDetails!, $"HTTP status: {status}");
        Assert.IsTrue(run.Remediation.Length > 0);
        Assert.AreEqual(0, run.Counts.Movies);
        Assert.AreEqual(connection.LastSuccessfulSync, (await fixture.Store.ReadAsync<Connection>("plex"))!.LastSuccessfulSync);
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<SourceItem>()).Length);
    }

    [TestMethod]
    public async Task OneKnownFailureDoesNotPreventOtherConnectionsFromImporting()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteManyAsync([fixture.Connection("plex") with { SecretCiphertext = "private-request-and-token" }, fixture.Connection("jellyfin", ProviderKind.Jellyfin)
        ]);
        fixture.Plex.ReadFailure = new HttpRequestException("private-request-and-token");
        fixture.Jellyfin.Snapshot = new ConnectorSnapshot { CatalogComplete = true, Items = [fixture.Movie("jellyfin")] };

        await fixture.Sync.RefreshAsync();

        var runs = await fixture.Store.ReadAllAsync<SyncRun>();
        Assert.AreEqual(1, runs.Select(run => run.BatchId).Distinct().Count());
        Assert.AreEqual(SyncRunStatus.Failed, runs.Single(run => run.ConnectionId == "plex").Status);
        Assert.AreEqual(SyncRunStatus.Succeeded, runs.Single(run => run.ConnectionId == "jellyfin").Status);
        Assert.IsFalse(JsonSerializer.Serialize(runs).Contains("private-request"));
        Assert.IsFalse(fixture.Sync.Running);
    }

    [TestMethod]
    public async Task CancellationMarksRunningAndPendingConnectionsAndReleasesActivity()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteManyAsync([fixture.Connection("plex"), fixture.Connection("jellyfin", ProviderKind.Jellyfin)]);
        using var cancellation = new CancellationTokenSource();
        fixture.Plex.Read = ct =>
        {
            cancellation.Cancel();
            return Task.FromCanceled<ConnectorSnapshot>(ct);
        };

        await Assert.ThrowsExceptionAsync<TaskCanceledException>(() => fixture.Sync.RefreshAsync(cancellation.Token));

        var runs = await fixture.Store.ReadAllAsync<SyncRun>();
        Assert.AreEqual(2, runs.Length);
        Assert.IsTrue(runs.All(run => run.Status == SyncRunStatus.Cancelled && run.FinishedAt.HasValue));
        Assert.IsFalse(fixture.Sync.Running);
        Assert.IsNull(fixture.SyncStatus.ActiveConnectionId);
    }

    [TestMethod]
    public async Task AnIndividualRetryImportsOnlyTheSelectedConnectionAndRecordsItsRequester()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteManyAsync([fixture.Connection("plex"), fixture.Connection("jellyfin", ProviderKind.Jellyfin)]);
        fixture.Plex.Snapshot = new ConnectorSnapshot { CatalogComplete = true, Items = [fixture.Movie("plex")] };
        fixture.Jellyfin.ReadFailure = new InvalidOperationException("The other connection must not be read.");

        await fixture.Sync.RefreshConnectionAsync("plex", "admin", default);

        var run = (await fixture.Store.ReadAllAsync<SyncRun>()).Single();
        Assert.AreEqual("plex", run.ConnectionId);
        Assert.AreEqual("admin", run.RequestedBy);
        Assert.AreEqual("manual", run.Trigger);
        Assert.AreEqual(SyncRunStatus.Succeeded, run.Status);
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<SourceItem>()).Length);
    }

    [TestMethod]
    public async Task UnexpectedFailuresPropagateAndLeaveAnInterruptedRecordWithoutRawExceptionText()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex") with
        {
            SecretCiphertext = "private-provider-details"
        });
        var failure = new InvalidOperationException("private-provider-details");
        fixture.Plex.ReadFailure = failure;

        Assert.AreSame(failure, await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => fixture.Sync.RefreshAsync()));

        var run = (await fixture.Store.ReadAllAsync<SyncRun>()).Single();
        Assert.AreEqual(SyncRunStatus.Interrupted, run.Status);
        StringAssert.Contains(run.TechnicalDetails!, "System.InvalidOperationException");
        Assert.IsFalse(JsonSerializer.Serialize(run).Contains("private-provider-details"));
        Assert.IsNull((await fixture.Store.ReadAsync<Connection>("plex"))!.Error);
    }

    [TestMethod]
    public async Task PreviewsAreBoundedWhileCountsIncludeEveryProcessedTitleAndPerson()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        fixture.Plex.Snapshot = new ConnectorSnapshot
        {
            CatalogComplete = true,
            Items =
            [
                .. Enumerable.Range(1, 105).Select(index => fixture.Movie("plex", index.ToString(), index.ToString()) with
                {
                    Title = new string('t', 250) + index
                })
            ],
            Users =
            [
                .. Enumerable.Range(1, 105).Select(index => new ExternalUser
                    { Id = "user-" + index, ConnectionId = "plex", ExternalId = index.ToString(), Name = "Person " + index })
            ]
        };

        await fixture.Sync.RefreshAsync();

        var run = (await fixture.Store.ReadAllAsync<SyncRun>()).Single();
        Assert.AreEqual(105, run.Counts.Movies);
        Assert.AreEqual(105, run.Counts.People);
        Assert.AreEqual(100, run.Titles.Length);
        Assert.AreEqual(100, run.People.Length);
        Assert.IsTrue(run.Titles.All(title => title.Title.Length <= 200));
    }
}
