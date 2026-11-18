using System.Text.Json;
using Microsoft.Data.Sqlite;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class NoticeRecipientReviewTests
{
    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task FirstVerifiedOrAddedScopesRequireInformedReviewWithoutChangingObligations(bool firstVerified)
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1);
        var original = JsonSerializer.Serialize(batch);
        clock.Now += TimeSpan.FromMinutes(1);
        var person = (await fixture.Store.ReadAsync<Person>("first"))!;
        var previous = person with
        {
            LibraryAccess = new() { Mode = LibraryAccessMode.Automatic },
            LibraryGrants = firstVerified ? [] : [new("plex:movies", clock.GetUtcNow().AddHours(1))],
            AllowedLibraryIds = firstVerified ? [] : ["plex:movies"]
        };
        var account = new ExternalUser { Id = "review-account", ConnectionId = "plex", ExternalId = "7", PersonId = person.Id };
        var access = new AccountLibraryAccess
        {
            Id = account.Id,
            ConnectionId = "plex",
            ExternalId = "7",
            ServerIdentity = "plex",
            Status = LibraryAccessStatus.Verified,
            Reason = LibraryAccessReason.None,
            VerifiedAt = clock.GetUtcNow(),
            LibraryIds = ["movies", "tv"]
        };
        var reconciled = LibraryAccessRules.Reconcile(previous, [account], new Dictionary<string, AccountLibraryAccess> { [account.Id] = access },
            new Dictionary<string, Connection> { ["plex"] = fixture.Connection("plex") with { ServerIdentity = "plex" } },
            [new LibraryCatalog { Id = "plex", ServerIdentity = "plex", Libraries = [new("movies", "Movies", "movie"), new("tv", "Shows", "show")] }],
            clock.GetUtcNow(), TimeSpan.FromHours(24));
        Assert.AreEqual(clock.GetUtcNow(), reconciled.LibraryAccessInvalidatedAt);
        await fixture.Store.WriteAsync(reconciled);
        var statuses = await fixture.Queries.NoticeRecipientStatusesAsync(batch.Id, new(), clock.GetUtcNow());
        Assert.AreEqual("heldReview", statuses.Items.Single(row => row.PersonId == "first").Disposition);
        Assert.IsTrue(statuses.Items.Single(row => row.PersonId == "first").RequiresReview);
        Assert.AreEqual(1, statuses.Summary.Eligible, "The independent stable recipient remains eligible under partial preparation.");
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Length);
        var review = await fixture.Reports.ReviewRecipientsAsync(batch.Id, default);
        Assert.IsTrue(review.CanPrepare, review.Blocker);
        Assert.AreEqual("accessChanged", review.Recipients.Single(entry => entry.PersonId == "first").Reason);
        Assert.AreEqual(original, JsonSerializer.Serialize((await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!));
        clock.Now += TimeSpan.FromMinutes(1);
        var updated = await fixture.Reports.PrepareRecipientRevisionAsync(batch.Id, batch.Revision, review.Fingerprint, "admin", default);
        Assert.AreEqual(batch.Revision + 1, updated.Revision);
        CollectionAssert.AreEqual(batch.NoticeRecipientIds, updated.NoticeRecipientIds);
        Assert.AreEqual(batch.NoticeDays, updated.NoticeDays);
        Assert.AreEqual(JsonSerializer.Serialize(batch.Targets), JsonSerializer.Serialize(updated.Targets));
        Assert.IsNull(updated.DeleteAfter);
        Assert.IsNull(updated.NoticesCompletedAt);
        Assert.AreEqual(clock.GetUtcNow().AddMinutes(-1), (await fixture.Store.ReadAsync<Person>("first"))!.LibraryAccessInvalidatedAt);
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "batch.notice-recipients.reviewed"));
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Length);
        Assert.AreEqual(0, fixture.Sender.Calls);
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        Assert.AreEqual(2, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Length);
    }

    [DataTestMethod]
    [DataRow("delivery")]
    [DataRow("capability")]
    [DataRow("revokedCapability")]
    [DataRow("readyOutbox")]
    public async Task AnyHistoricalRevisionDeliveryOrCapabilityBlocksRecapture(string history)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1);
        if (history == "delivery")
        {
            await fixture.Store.WriteAsync(new ReportDelivery { Id = "prior", BatchId = batch.Id, BatchRevision = batch.Revision - 1, Status = DeliveryStatus.Failed, SmtpAttemptCount = 0 });
        }
        else if (history == "readyOutbox")
        {
            await fixture.Store.WriteAsync(new CleanupReadyNotification { Id = "prior-ready", BatchId = batch.Id, Revision = batch.Revision - 1 });
        }
        else
        {
            await fixture.Store.WriteAsync(new PublicNoticeGrant { Id = "old-cap", BatchId = batch.Id, Revision = batch.Revision - 1 });
            if (history == "revokedCapability")
            {
                await fixture.Store.DeleteAsync<PublicNoticeGrant>("old-cap");
            }
        }
        var review = await fixture.Reports.ReviewRecipientsAsync(batch.Id, default);
        Assert.IsFalse(review.CanPrepare);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Reports.PrepareRecipientRevisionAsync(batch.Id, batch.Revision, review.Fingerprint, "admin", default));
        Assert.AreEqual(batch.Revision, (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.Revision);
    }

    [DataTestMethod]
    [DataRow("deny")]
    [DataRow("stale")]
    [DataRow("identity")]
    [DataRow("optout")]
    public async Task CurrentUnsafeRecipientCannotBeRemovedOrRecaptured(string change)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1);
        var person = (await fixture.Store.ReadAsync<Person>("first"))!;
        await fixture.Store.WriteAsync(change switch
        {
            "deny" => person with { AllowedLibraryIds = [], LibraryAccessConfirmed = false },
            "stale" => person with { LibraryGrants = [new("plex:movies", fixture.Now.AddMinutes(-1))] },
            "identity" => person with { SystemIdentityInvalidatedAt = fixture.Now.AddMinutes(1) },
            _ => person with { ReportEnabled = false }
        });
        var review = await fixture.Reports.ReviewRecipientsAsync(batch.Id, default);
        Assert.IsFalse(review.CanPrepare);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Reports.PrepareRecipientRevisionAsync(batch.Id, batch.Revision, review.Fingerprint, "admin", default));
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

    [TestMethod]
    public async Task ChangedReviewedFactsAndCancelledCommandPreserveTheOldRevision()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1);
        var review = await fixture.Reports.ReviewRecipientsAsync(batch.Id, default);
        var person = (await fixture.Store.ReadAsync<Person>("first"))!;
        await fixture.Store.WriteAsync(person with { Name = "Reviewed facts changed" });
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Reports.PrepareRecipientRevisionAsync(batch.Id, batch.Revision, review.Fingerprint, "admin", default));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsExceptionAsync<TaskCanceledException>(() => fixture.Reports.PrepareRecipientRevisionAsync(batch.Id, batch.Revision, review.Fingerprint, "admin", cancelled.Token));
        Assert.AreEqual(batch.Revision, (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.Revision);
    }
    [TestMethod]
    public async Task FailedAuditCommitRollsBackRevisionAndCapture()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1);
        var review = await fixture.Reports.ReviewRecipientsAsync(batch.Id, default);
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "CREATE TRIGGER reject_review BEFORE INSERT ON documents WHEN new.type='AuditEntry' AND json_extract(new.json,'$.action')='batch.notice-recipients.reviewed' BEGIN SELECT RAISE(ABORT,'synthetic review rollback'); END";
        await command.ExecuteNonQueryAsync();
        await Assert.ThrowsExceptionAsync<SqliteException>(() => fixture.Reports.PrepareRecipientRevisionAsync(batch.Id, batch.Revision, review.Fingerprint, "admin", default));
        var current = (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!;
        Assert.AreEqual(batch.Revision, current.Revision);
        Assert.AreEqual(batch.NoticesStartedAt, current.NoticesStartedAt);
        Assert.IsFalse((await fixture.Store.ReadAllAsync<AuditEntry>()).Any(entry => entry.Action == "batch.notice-recipients.reviewed"));
    }

    [TestMethod]
    public async Task CanonicalKeyDoesNotPermitChangedPhysicalInventory()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1);
        var source = (await fixture.Store.ReadAllAsync<SourceItem>()).Single();
        await fixture.Store.WriteAsync(source with { Files = [new("/movies/different-private-copy.mkv", 2000)] });
        var review = await fixture.Reports.ReviewRecipientsAsync(batch.Id, default);
        Assert.IsFalse(review.CanPrepare);
        StringAssert.Contains(review.Blocker!, "frozen");
    }

    [TestMethod]
    public async Task ARevisionRaceAndEstablishedWaitingNeverCreateAnotherCapture()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1);
        var review = await fixture.Reports.ReviewRecipientsAsync(batch.Id, default);
        await fixture.Reports.PrepareRecipientRevisionAsync(batch.Id, batch.Revision, review.Fingerprint, "first-admin", default);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Reports.PrepareRecipientRevisionAsync(batch.Id, batch.Revision, review.Fingerprint, "second-admin", default));
        var current = (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!;
        await fixture.Store.WriteAsync(current with { NoticesCompletedAt = fixture.Now, DeleteAfter = fixture.Now.AddDays(2) });
        Assert.IsFalse((await fixture.Reports.ReviewRecipientsAsync(batch.Id, default)).CanPrepare);
    }

    [TestMethod]
    public async Task QueuedReviewReadsLatestFactsAfterConcurrentAccountLease()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1);
        var review = await fixture.Reports.ReviewRecipientsAsync(batch.Id, default);
        Task<CleanupBatch> pending;
        using (await fixture.Gate.EnterAccountChangeAsync())
        {
            pending = fixture.Reports.PrepareRecipientRevisionAsync(batch.Id, batch.Revision, review.Fingerprint, "admin", default);
            Assert.IsFalse(pending.IsCompleted);
            var person = (await fixture.Store.ReadAsync<Person>("first"))!;
            await fixture.Store.WriteAsync(person with { AllowedLibraryIds = [], LibraryAccessConfirmed = false });
        }
        await Assert.ThrowsExceptionAsync<ReportingException>(() => pending);
        Assert.AreEqual(batch.Revision, (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.Revision);
    }

    [DataTestMethod]
    [DataRow(CleanupScopeKind.WholeTitle)]
    [DataRow(CleanupScopeKind.Season)]
    [DataRow(CleanupScopeKind.Episode)]
    public void TvReviewProvesExactCurrentEpisodeInventory(CleanupScopeKind scope)
    {
        var connection = new Connection { Id = "plex", Enabled = true, ServerIdentity = "server" };
        var root = new SourceItem { Id = "series", ConnectionId = "plex", ExternalId = "series", LibraryId = "tv", Kind = MediaKind.Series };
        var episode = new SourceItem
        {
            Id = "episode",
            ConnectionId = "plex",
            ExternalId = "episode",
            SeriesExternalId = "series",
            LibraryId = "tv",
            Kind = MediaKind.Episode,
            SeasonNumber = 1,
            EpisodeNumber = 1,
            Files = [new("/shows/series/episode.mkv", 100)]
        };
        var title = new CatalogTitle { Key = "series-key", Kind = MediaKind.Series, Sources = [root], Leaves = [episode], LibraryIds = ["plex:tv"] };
        var frozen = CleanupScopes.Build(title, [root], [episode], [connection], scope, scope == CleanupScopeKind.WholeTitle ? null : 1, scope == CleanupScopeKind.Episode ? 1 : null);
        var batch = new CleanupBatch
        {
            Targets = [new() { ItemKey = frozen.Key, ParentTitleKey = frozen.ParentTitleKey, ScopeKind = scope, SeasonNumber = frozen.SeasonNumber,
            EpisodeNumber = frozen.EpisodeNumber, Fingerprint = frozen.Fingerprint, AssetKeys = frozen.AssetKeys, SourceItemIds = frozen.Sources.Select(source => source.Id).ToArray(), EpisodeSourceItemIds = [episode.Id], LibraryIds = ["plex:tv"] }]
        };
        var snapshot = new LibrarySnapshot([connection], [root, episode], [title], [], [], [], [], [], [], []);
        Assert.IsTrue(NoticeRecipientReviewProof.Matches(batch, snapshot));
        Assert.IsFalse(NoticeRecipientReviewProof.Matches(batch, snapshot with { Sources = [root, episode with { Files = [new("/shows/series/replaced.mkv", 200)] }] }));
    }

    [TestMethod]
    public async Task ReviewAndConfirmationDoNotWaitForHeldProviderIo()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Plex.Read = async ct =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(ct);
            return fixture.Plex.Snapshot;
        };
        var import = fixture.Sync.RefreshConnectionAsync("plex", "admin", default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            var review = await fixture.Reports.ReviewRecipientsAsync(batch.Id, default).WaitAsync(TimeSpan.FromSeconds(2));
            Assert.IsTrue(review.CanPrepare, review.Blocker);
            var updated = await fixture.Reports.PrepareRecipientRevisionAsync(batch.Id, batch.Revision, review.Fingerprint, "admin", default).WaitAsync(TimeSpan.FromSeconds(2));
            Assert.AreEqual(batch.Revision + 1, updated.Revision);
            Assert.IsFalse(import.IsCompleted);
        }
        finally
        {
            release.TrySetResult();
            await import.WaitAsync(TimeSpan.FromSeconds(10));
        }
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

    [DataTestMethod]
    [DataRow(DeliveryStatus.Queued)]
    [DataRow(DeliveryStatus.Sending)]
    [DataRow(DeliveryStatus.Accepted)]
    [DataRow(DeliveryStatus.Uncertain)]
    [DataRow(DeliveryStatus.Excluded)]
    public async Task HistoricalAttemptStatesNeverBecomeAReviewableEmptyOutbox(DeliveryStatus status)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1);
        await fixture.Store.WriteAsync(new ReportDelivery { Id = "historical-attempt", BatchId = batch.Id, BatchRevision = batch.Revision - 1, Status = status });
        var review = await fixture.Reports.ReviewRecipientsAsync(batch.Id, default);
        Assert.IsFalse(review.CanPrepare);
        Assert.AreEqual(status, (await fixture.Store.ReadAsync<ReportDelivery>("historical-attempt"))!.Status);
    }

    [TestMethod]
    public async Task HistoryChecksSeekExistingDeliveryAndFullRevokedCapabilityIndexes()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "EXPLAIN QUERY PLAN SELECT EXISTS(SELECT 1 FROM documents WHERE type='ReportDelivery' AND json_extract(json,'$.batchId')=$batch) OR EXISTS(SELECT 1 FROM public_notice_grants WHERE batch=$batch)";
        command.Parameters.AddWithValue("$batch", "plan");
        await using var reader = await command.ExecuteReaderAsync();
        var plan = new List<string>();
        while (await reader.ReadAsync())
        {
            plan.Add(reader.GetString(3));
        }
        Assert.IsTrue(plan.Any(row => row.Contains("reporting_delivery_batch", StringComparison.Ordinal)), string.Join("; ", plan));
        Assert.IsTrue(plan.Any(row => row.Contains("public_notice_grant_history", StringComparison.Ordinal)), string.Join("; ", plan));
    }

}
