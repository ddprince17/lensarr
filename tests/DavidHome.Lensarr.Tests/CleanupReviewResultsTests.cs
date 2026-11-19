using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class CleanupReviewResultsTests
{
    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ActionPagePreservesOriginalWholeTitleVersusFiniteMonitoringDiscriminator(bool finite)
    {
        await using var fixture = new TestFixture();
        var (store, job, evidence, review) = await PrepareAsync(fixture);
        review.Items[0] = review.Items[0] with
        {
            Actions = [new CleanupAction
        {
            Kind = "unmonitor", Provider = finite ? ProviderKind.Sonarr : ProviderKind.Radarr,
            ConnectionId = "manager", ConnectionName = "Reviewed manager", SourceItemId = "original-source",
            EpisodeMonitoring = finite ? new EpisodeMonitoringPlan { SeriesId = 1, EpisodeIds = [11, 12, 13], SourceItemIds = ["a", "b", "c"] } : null
        }]
        };
        Assert.IsTrue(await store.CompleteAsync(job, evidence, review, fixture.Now, default));
        var page = await store.ActionsAsync(job.BatchId, job.Revision, job.Generation, 0, new(), fixture.Now, default);
        var action = page.Items.Single();
        Assert.AreEqual(finite, action.EpisodeMonitoring is not null);
        Assert.AreEqual(finite ? 3 : 0, action.MonitoringEpisodeCount);
        Assert.AreEqual(finite ? ProviderKind.Sonarr : ProviderKind.Radarr, action.Provider);
        var json = System.Text.Json.JsonSerializer.SerializeToElement(action, ModelJson.Options);
        Assert.AreEqual(finite ? System.Text.Json.JsonValueKind.Object : System.Text.Json.JsonValueKind.Null,
            json.GetProperty("episodeMonitoring").ValueKind);
        if (finite)
        {
            Assert.AreEqual(0, action.EpisodeMonitoring!.EpisodeIds.Length);
        }
        var manifest = await store.ManifestAsync(job.BatchId, review.Id, job.Revision, false, default);
        Assert.AreEqual(finite, manifest.Items.Single().Actions.Single().EpisodeMonitoring is not null);
        Assert.AreEqual(0, fixture.Plex.Deletes);
        Assert.AreEqual(0, fixture.Sonarr.Unmonitors);
    }

    [TestMethod]
    public async Task ImmutableItemsAndFilesPageWithoutArraysAndRoundTripTheExactManifest()
    {
        await using var fixture = new TestFixture();
        var (store, job, evidence, review) = await PrepareAsync(fixture, items: 30, files: 60);
        Assert.IsTrue(await store.CompleteAsync(job, evidence, review, fixture.Now, default));
        Assert.IsFalse(await store.CompleteAsync(job, evidence, review, fixture.Now, default));
        var status = await store.StatusAsync(job.BatchId, fixture.Now, default);
        Assert.IsTrue(status.CanConfirm);
        Assert.AreEqual(30, status.TotalCount);
        var first = await store.ItemsAsync(job.BatchId, job.Revision, job.Generation, new() { PageSize = 25 }, fixture.Now, default);
        Assert.AreEqual(25, first.Items.Length);
        Assert.IsTrue(first.HasMore);
        Assert.IsTrue(first.Items.All(item => item.Actions.Length == 0 && item.EpisodeLabels.Length == 0 && item.ActionCount == 1));
        var second = await store.ItemsAsync(job.BatchId, job.Revision, job.Generation, new() { PageSize = 25, Cursor = first.NextCursor }, fixture.Now, default);
        Assert.AreEqual(5, second.Items.Length);
        Assert.IsFalse(second.HasMore);
        Assert.AreEqual(30, first.Items.Concat(second.Items).Select(item => item.Position).Distinct().Count());
        var files = new List<MediaFile>();
        string? cursor = null;
        do
        {
            var page = await store.FilesAsync(job.BatchId, job.Revision, job.Generation, 0, 0,
                new() { PageSize = 25, Cursor = cursor }, fixture.Now, default);
            Assert.AreEqual(60, page.TotalCount);
            files.AddRange(page.Items);
            cursor = page.NextCursor;
        }
        while (cursor is not null);
        Assert.AreEqual(60, files.Count);
        var manifest = await store.ManifestAsync(job.BatchId, review.Id, job.Revision, false, default);
        Assert.AreEqual(ReportingCleanupReviewResults.Stamp(review.Items), manifest.Stamp);
        CollectionAssert.AreEqual(review.Items[0].Actions[0].Files, manifest.Items[0].Actions[0].Files);
        CollectionAssert.AreEqual(review.Items[0].Actions[0].AffectedSourceItemIds, manifest.Items[0].Actions[0].AffectedSourceItemIds);
        Assert.AreEqual(409, (await Assert.ThrowsExceptionAsync<ReportingException>(() => store.ManifestAsync(job.BatchId, review.Id, job.Revision, true, default))).StatusCode);
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await using var mutation = connection.CreateCommand();
        mutation.CommandText = "UPDATE cleanup_review_files SET json='{}' WHERE review=$id";
        mutation.Parameters.AddWithValue("$id", review.Id);
        await Assert.ThrowsExceptionAsync<SqliteException>(() => mutation.ExecuteNonQueryAsync());
        mutation.CommandText = "INSERT INTO cleanup_review_episode_labels(review,item_position,position,label) VALUES($id,0,0,'late row')";
        await Assert.ThrowsExceptionAsync<SqliteException>(() => mutation.ExecuteNonQueryAsync());
    }

    [TestMethod]
    public async Task IndependentCopyActionsPageWithoutFileOrMembershipArrays()
    {
        await using var fixture = new TestFixture();
        var (store, job, evidence, review) = await PrepareAsync(fixture, copies: 55);
        Assert.AreEqual(55, review.Items.Single().Actions.Length);
        Assert.IsTrue(await store.CompleteAsync(job, evidence, review, fixture.Now, default));
        var all = new List<CleanupAction>();
        string? cursor = null;
        do
        {
            var page = await store.ActionsAsync(job.BatchId, job.Revision, job.Generation, 0,
                new() { PageSize = 25, Cursor = cursor }, fixture.Now, default);
            Assert.AreEqual(55, page.TotalCount);
            Assert.IsTrue(page.Items.All(action => action.Files.Length == 0 && action.AffectedSourceItemIds.Length == 0 && action.FileCount == 1));
            all.AddRange(page.Items);
            cursor = page.NextCursor;
        }
        while (cursor is not null);
        Assert.AreEqual(55, all.Select(action => action.Position).Distinct().Count());
        var manifest = await store.ManifestAsync(job.BatchId, review.Id, job.Revision, false, default);
        Assert.AreEqual(ReportingCleanupReviewResults.Stamp(review.Items), manifest.Stamp);
    }

    [DataTestMethod]
    [DataRow("evidence")]
    [DataRow("replacement")]
    [DataRow("expiry")]
    [DataRow("cancel")]
    public async Task StaleOwnerFactsAndClockCannotPublishAnyPartialResult(string change)
    {
        await using var fixture = new TestFixture();
        var (store, job, evidence, review) = await PrepareAsync(fixture);
        if (change == "evidence")
        {
            await fixture.Store.WriteAsync(new Protection { Id = "new-rule", ItemKey = review.Items[0].ItemKey });
        }
        else if (change == "replacement")
        {
            await fixture.Store.WriteAsync(evidence.Batch with { Revision = evidence.Batch.Revision + 1 });
        }
        else if (change == "cancel")
        {
            await fixture.Workflow.CancelAsync(job.BatchId, "admin", default);
        }
        else
        {
            evidence = evidence with { ValidUntil = fixture.Now.AddSeconds(-1) };
        }
        Assert.IsFalse(await store.CompleteAsync(job, evidence, review, fixture.Now, default));
        Assert.IsFalse((await store.StatusAsync(job.BatchId, fixture.Now, default)).CanConfirm);
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM cleanup_review_results";
        Assert.AreEqual(0L, (long)(await command.ExecuteScalarAsync())!);
    }

    [TestMethod]
    public async Task NewRefreshKeepsOldPagesVisibleButBindsCursorsToTheirGeneration()
    {
        await using var fixture = new TestFixture();
        var (store, job, evidence, review) = await PrepareAsync(fixture, items: 30);
        Assert.IsTrue(await store.CompleteAsync(job, evidence, review, fixture.Now, default));
        var first = await store.ItemsAsync(job.BatchId, job.Revision, job.Generation, new() { PageSize = 25 }, fixture.Now, default);
        var next = await store.RequestAsync(job.BatchId, job.Revision, job.Generation, true, fixture.Now, default);
        Assert.IsTrue(next.Stale);
        Assert.IsFalse(next.CanConfirm);
        Assert.AreEqual(review.Id, next.ReviewId);
        var stale = await store.ItemsAsync(job.BatchId, job.Revision, job.Generation,
            new() { PageSize = 25, Cursor = first.NextCursor }, fixture.Now, default);
        Assert.IsTrue(stale.Stale);
        Assert.AreEqual(5, stale.Items.Length);
        var replacement = (await store.TryClaimAsync("next", fixture.Now, fixture.Now.AddMinutes(2), default))!;
        var current = (await store.CaptureAsync(replacement, fixture.Now, default))!;
        var newer = BuildReview(current);
        Assert.IsTrue(await store.CompleteAsync(replacement, current, newer, fixture.Now, default));
        Assert.AreEqual(400, (await Assert.ThrowsExceptionAsync<ReportingException>(() => store.ItemsAsync(job.BatchId, job.Revision, replacement.Generation,
            new() { PageSize = 25, Cursor = first.NextCursor }, fixture.Now, default))).StatusCode);
    }

    [TestMethod]
    public async Task ProvisionalCompletionWaitsForTheCanonicalReadyTransitionWithoutRepeatedWork()
    {
        await using var fixture = new TestFixture();
        var (store, job, evidence, review) = await PrepareAsync(fixture, ready: false);
        Assert.IsFalse(job.ForReady);
        Assert.IsTrue(await store.CompleteAsync(job, evidence, review, fixture.Now, default));
        var provisional = await store.StatusAsync(job.BatchId, fixture.Now, default);
        Assert.AreEqual("provisional", provisional.Status);
        Assert.IsFalse(provisional.CanConfirm);
        var opened = await store.RequestAsync(job.BatchId, job.Revision, job.Generation, false, fixture.Now, default);
        Assert.AreEqual(job.Generation, opened.RequestedGeneration);
        Assert.IsNull(await store.TryClaimAsync("repeat", job.Deadline.AddSeconds(1), job.Deadline.AddMinutes(1), default));
        await fixture.Store.WriteAsync(evidence.Batch with { Status = BatchStatus.Ready, ReadyAt = job.Deadline.AddSeconds(1) });
        var current = (await store.TryClaimAsync("ready", job.Deadline.AddSeconds(1), job.Deadline.AddMinutes(1), default))!;
        Assert.IsTrue(current.ForReady);
        Assert.IsTrue(current.Generation > job.Generation);
        Assert.IsFalse((await store.StatusAsync(job.BatchId, job.Deadline.AddSeconds(1), default)).CanConfirm);
    }

    [TestMethod]
    public async Task FailedRefreshCannotRestoreOldAuthority()
    {
        await using var fixture = new TestFixture();
        var (store, job, evidence, review) = await PrepareAsync(fixture);
        Assert.IsTrue(await store.CompleteAsync(job, evidence, review, fixture.Now, default));
        await store.RequestAsync(job.BatchId, job.Revision, job.Generation, true, fixture.Now, default);
        var refresh = (await store.TryClaimAsync("refresh", fixture.Now, fixture.Now.AddMinutes(2), default))!;
        Assert.IsTrue(await store.FailAsync(refresh, fixture.Now, default));
        var failed = await store.StatusAsync(job.BatchId, fixture.Now, default);
        Assert.AreEqual("failed", failed.Status);
        Assert.IsTrue(failed.Stale);
        Assert.IsFalse(failed.CanConfirm);
        Assert.AreEqual(review.Id, failed.ReviewId);
        Assert.AreEqual(1, (await store.ItemsAsync(job.BatchId, job.Revision, job.Generation, new(), fixture.Now, default)).Items.Length);
    }

    [TestMethod]
    public async Task ReadyHeaderWithoutAnyCatchUpJobRequestsCurrentChecksImmediately()
    {
        await using var fixture = new TestFixture();
        var (store, job, _, _) = await PrepareAsync(fixture);
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM cleanup_review_jobs";
        await command.ExecuteNonQueryAsync();
        await store.RequestAsync(job.BatchId, job.Revision, null, false, fixture.Now, default);
        var requested = (await store.TryClaimAsync("current", fixture.Now, fixture.Now.AddMinutes(2), default))!;
        Assert.IsTrue(requested.ForReady);
    }

    [TestMethod]
    public async Task LaterFileFailureRollsBackHeaderItemsAndActionsTogether()
    {
        await using var fixture = new TestFixture();
        var (store, job, evidence, review) = await PrepareAsync(fixture, files: 60);
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "CREATE TRIGGER fail_review_file BEFORE INSERT ON cleanup_review_files WHEN NEW.position=30 BEGIN SELECT RAISE(ABORT,'Synthetic review rollback'); END";
        await command.ExecuteNonQueryAsync();
        await Assert.ThrowsExceptionAsync<SqliteException>(() => store.CompleteAsync(job, evidence, review, fixture.Now, default));
        command.CommandText = "SELECT (SELECT count(*) FROM cleanup_review_results)+(SELECT count(*) FROM cleanup_review_items)+(SELECT count(*) FROM cleanup_review_actions)+(SELECT count(*) FROM cleanup_review_files)";
        Assert.AreEqual(0L, (long)(await command.ExecuteScalarAsync())!);
        Assert.IsFalse((await store.StatusAsync(job.BatchId, fixture.Now, default)).CanConfirm);
    }

    [TestMethod]
    public async Task ExpiryDuringResultWritesRollsBackBeforeCurrentCanBePublished()
    {
        var clock = new RetryCommitTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        var (store, job, evidence, review) = await PrepareAsync(fixture, files: 60);
        evidence = evidence with { ValidUntil = fixture.Now.AddSeconds(30) };
        clock.ExpireOnSecondRead(evidence.ValidUntil);
        Assert.IsFalse(await store.CompleteAsync(job, evidence, review, fixture.Now, default));
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT (SELECT count(*) FROM cleanup_review_results)+(SELECT count(*) FROM cleanup_review_files)";
        Assert.AreEqual(0L, (long)(await command.ExecuteScalarAsync())!);
    }

    [TestMethod]
    public async Task SelectiveTvMembershipAndLabelsRoundTripWithoutEnteringDisplayPages()
    {
        await using var fixture = new TestFixture();
        var seed = await TvBrowseFixture.SeedAsync(fixture, 1, 3, unknown: false);
        var server = (await fixture.Store.ReadAsync<Connection>("plex"))!;
        await fixture.Store.WriteAsync(server with { UnmonitorBeforeDelete = true });
        await fixture.Store.WriteAsync(fixture.Connection("sonarr", ProviderKind.Sonarr) with { MediaServerConnectionId = server.Id });
        var scope = CleanupScopes.Resolve(await fixture.Catalog.ReadCatalogAsync(), CleanupScopes.Key(seed.Roots[0], 0));
        var target = new CleanupTarget
        {
            ItemKey = scope.Key,
            ParentTitleKey = scope.ParentTitleKey,
            ScopeKind = scope.ScopeKind,
            SeasonNumber = 0,
            Title = scope.Title,
            Fingerprint = scope.Fingerprint,
            AssetKeys = scope.AssetKeys,
            LibraryIds = scope.LibraryIds,
            SourceItemIds = scope.Sources.Select(source => source.Id).ToArray(),
            EpisodeSourceItemIds = scope.Leaves.Select(source => source.Id).ToArray(),
            EpisodeLabels = scope.Leaves.Select(leaf => CleanupScopes.Label(leaf)).ToArray()
        };
        var batch = new CleanupBatch
        {
            Id = "tv-ready",
            Revision = 1,
            Status = BatchStatus.Ready,
            NoticeDays = 0,
            NoticesStartedAt = fixture.Now.AddDays(-2),
            NoticesCompletedAt = fixture.Now.AddDays(-1),
            DeleteAfter = fixture.Now.AddDays(-1),
            Targets = [target],
            Policy = new() { IncludeNeverPlayed = true }
        };
        await fixture.Store.WriteAsync(batch);
        var store = new SqliteCleanupReviewStore(fixture.DatabasePath, fixture.Clock);
        var job = (await store.TryClaimAsync("worker", fixture.Now, fixture.Now.AddMinutes(2), default))!;
        var evidence = (await store.CaptureAsync(job, fixture.Now, default))!;
        var candidate = evidence.Candidates.Single();
        var reasons = candidate.Reasons.ToList();
        var actions = await fixture.Cleanup.ActionsAsync(candidate.Metrics.Item,
            new LibrarySnapshot(evidence.Connections, [], [], [], [], [], [], [], [], []), reasons, default);
        var review = new CleanupExecutionReview
        {
            BatchId = batch.Id,
            BatchRevision = batch.Revision,
            Items = [new() { ItemKey = target.ItemKey, Title = target.Title, ScopeKind = target.ScopeKind,
                EpisodeLabels = target.EpisodeLabels, Kind = MediaKind.Series, Fingerprint = scope.Fingerprint,
                Eligible = candidate.Eligible && reasons.Count == 0, Reasons = [.. reasons], Actions = actions }]
        };
        Assert.IsTrue(await store.CompleteAsync(job, evidence, review, fixture.Now, default));
        var displayed = await store.ActionsAsync(batch.Id, batch.Revision, job.Generation, 0, new() { PageSize = 25 }, fixture.Now, default);
        var monitoring = displayed.Items.Single(action => action.Kind == "unmonitor");
        Assert.AreEqual(3, monitoring.MonitoringEpisodeCount);
        Assert.AreEqual(0, monitoring.EpisodeMonitoring!.EpisodeIds.Length);
        var labels = new List<string>();
        string? cursor = null;
        do
        {
            var page = await store.EpisodesAsync(batch.Id, batch.Revision, job.Generation, 0,
                new() { PageSize = 1, Cursor = cursor }, fixture.Now, default);
            Assert.AreEqual(3, page.TotalCount);
            labels.AddRange(page.Items);
            cursor = page.NextCursor;
        }
        while (cursor is not null);
        CollectionAssert.AreEqual(target.EpisodeLabels, labels.ToArray());
        var loaded = await store.ManifestAsync(batch.Id, review.Id, batch.Revision, false, default);
        var expected = actions.Single(action => action.Kind == "unmonitor");
        var actual = loaded.Items.Single().Actions.Single(action => action.Kind == "unmonitor");
        CollectionAssert.AreEqual(expected.EpisodeMonitoring!.EpisodeIds, actual.EpisodeMonitoring!.EpisodeIds);
        CollectionAssert.AreEqual(expected.EpisodeMonitoring.SourceItemIds, actual.EpisodeMonitoring.SourceItemIds);
        Assert.AreEqual(ReportingCleanupReviewResults.Stamp(review.Items), loaded.Stamp);
        Assert.AreEqual(0, fixture.Sonarr.Unmonitors);
        Assert.AreEqual(0, fixture.Plex.Deletes);
    }

    internal static async Task<(SqliteCleanupReviewStore Store, CleanupReviewJob Job, CleanupReviewEvidence Evidence, CleanupExecutionReview Review)>
        PrepareAsync(TestFixture fixture, int items = 1, int files = 1, int copies = 1, bool ready = true)
    {
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        var sources = Enumerable.Range(0, items).SelectMany(item => Enumerable.Range(0, copies).Select(copy =>
            fixture.Movie("plex", $"{item}-{copy}", (1000 + item).ToString()) with
            {
                Title = $"Synthetic {item:D3}",
                Files = [.. Enumerable.Range(0, item == 0 ? files : 1).Select(file => new MediaFile($"/movies/{item}-{copy}-{file}.mkv", 1000))]
            })).ToArray();
        await fixture.SeedAsync(sources);
        var catalog = await fixture.Catalog.ReadCatalogAsync();
        var scopes = catalog.Titles.OrderBy(title => title.Title).Select(title => CleanupScopes.Resolve(catalog, title.Key)).ToArray();
        var batch = new CleanupBatch
        {
            Id = "ready",
            Revision = 1,
            Status = ready ? BatchStatus.Ready : BatchStatus.Waiting,
            NoticesStartedAt = fixture.Now.AddDays(-2),
            NoticesCompletedAt = ready ? fixture.Now.AddDays(-1) : fixture.Now,
            DeleteAfter = ready ? fixture.Now.AddDays(-1) : fixture.Now.AddDays(2),
            NoticeDays = ready ? 0 : 2,
            Policy = new() { IncludeNeverPlayed = true },
            Targets = [.. scopes.Select(scope => new CleanupTarget { ItemKey = scope.Key, ParentTitleKey = scope.ParentTitleKey,
                Title = scope.Title, ScopeKind = scope.ScopeKind, Fingerprint = scope.Fingerprint, SourceItemIds = scope.Sources.Select(source => source.Id).ToArray(),
                AssetKeys = scope.AssetKeys, LibraryIds = scope.LibraryIds })]
        };
        await fixture.Store.WriteAsync(batch);
        var store = new SqliteCleanupReviewStore(fixture.DatabasePath, fixture.Clock);
        await store.RequestAsync(batch.Id, batch.Revision, null, false, fixture.Now, default);
        var job = (await store.TryClaimAsync("worker", fixture.Now, fixture.Now.AddMinutes(2), default))!;
        var evidence = (await store.CaptureAsync(job, fixture.Now, default))!;
        return (store, job, evidence, BuildReview(evidence));
    }

    internal static CleanupExecutionReview BuildReview(CleanupReviewEvidence evidence)
    {
        var snapshot = new LibrarySnapshot(evidence.Connections, [], [], [], [], [], [], [], [], []);
        var rows = evidence.Batch.Targets.Select(target =>
        {
            var candidate = evidence.Candidates.Single(item => item.Metrics.Item.Key == target.ItemKey);
            var reasons = candidate.Reasons.ToList();
            var actions = CleanupActions.Build(candidate.Metrics.Item, snapshot, reasons);
            return new CleanupReviewItem
            {
                ItemKey = target.ItemKey,
                Title = target.Title,
                ScopeKind = target.ScopeKind,
                Kind = candidate.Metrics.Item.Kind,
                Fingerprint = candidate.Metrics.Item.Fingerprint,
                Eligible = candidate.Eligible && reasons.Count == 0,
                Reasons = [.. reasons],
                Actions = actions,
                EpisodeLabels = target.EpisodeLabels,
                FileCount = candidate.Metrics.Item.AssetKeys.Length
            };
        }).ToArray();
        return new()
        {
            BatchId = evidence.Batch.Id,
            BatchRevision = evidence.Batch.Revision,
            Items = rows,
            CreatedAt = evidence.CheckedAt,
            ExpiresAt = evidence.ValidUntil,
            Stamp = ReportingCleanupReviewResults.Stamp(rows)
        };
    }
}
