using System.Net;
using System.Net.Http.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class TvCleanupTests
{
    private static Connection Connection(TestFixture fixture, string id, ProviderKind kind = ProviderKind.Plex) =>
        fixture.Connection(id, kind) with { ServerIdentity = "test-server" };

    private static async Task<string> SeedAsync(TestFixture fixture, int count = 3)
    {
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(Connection(fixture, "plex"));
        var root = fixture.Movie("plex", "show") with { Kind = MediaKind.Series, Title = "Harbor", LibraryId = "tv", Files = [], ProviderIds = new() { ["tvdb"] = "123" } };
        var leaves = Enumerable.Range(1, count).Select(number => fixture.Movie("plex", "ep" + number) with
        {
            Kind = MediaKind.Episode,
            Title = "Episode " + number,
            LibraryId = "tv",
            SeriesExternalId = "show",
            SeriesTitle = "Harbor",
            SeasonNumber = 1,
            EpisodeNumber = number,
            ContentGuid = "plex://episode/" + number,
            ItemDeletionVerified = true,
            ProviderIds = new() { ["tvdb"] = (500 + number).ToString() },
            Files = [new("/movies/Harbor/ep" + number + ".mkv", 1000, null, "media" + number, "part" + number)]
        }).ToArray();
        await fixture.SeedAsync([root, .. leaves]);
        fixture.Plex.Verified = [root, .. leaves];
        fixture.Plex.Snapshot = new() { CatalogComplete = true, Items = [root, .. leaves] };
        return (await fixture.Catalog.ReadAsync()).Titles.Single().Key;
    }

    private static async Task<CleanupBatch> ReadyAsync(TestFixture fixture, string[] keys)
    {
        var batch = await fixture.Cleanup.CreateAsync("Exact TV", new() { IncludeNeverPlayed = true }, keys, "admin", default);
        await fixture.Workflow.StartNoticesAsync(batch.Id, "admin", default, 0);
        await fixture.Workflow.ConfirmNoticesAsync(batch.Id, "admin", default);
        await fixture.Lifecycle.ProcessAsync(default);
        return batch;
    }

    [DataTestMethod]
    [DataRow("review")]
    [DataRow("queue")]
    [DataRow("execute")]
    public async Task FreshAncestorPolicyFailureCannotBypassFinalLifecycleGuards(string stage)
    {
        await using var fixture = new TestFixture();
        var root = await SeedAsync(fixture);
        var batch = await ReadyAsync(fixture, [CleanupScopes.Key(root, 1, 1)]);
        var review = await fixture.PrepareCleanupReviewAsync(batch.Id, default);
        if (stage == "execute")
        {
            await fixture.Workflow.QueueExecutionAsync(batch.Id, review.Id, "admin", default);
        }
        await fixture.Store.WriteAsync(new PlayEvent
        {
            Id = "late-sibling-play",
            ExternalEventId = "late-sibling-play",
            ConnectionId = "plex",
            MediaServerConnectionId = "plex",
            ExternalItemId = "ep2",
            ExternalUserId = "someone",
            StartedAt = fixture.Now.AddMinutes(-1),
            Evidence = EvidenceKind.NativeHistory
        });
        if (stage == "review")
        {
            var blocked = await fixture.PrepareCleanupReviewAsync(batch.Id, default);
            Assert.IsTrue(blocked.Items.All(item => !item.Eligible));
        }
        else if (stage == "queue")
        {
            await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Workflow.QueueExecutionAsync(batch.Id, review.Id, "admin", default));
        }
        else
        {
            await fixture.Cleanup.ExecuteAsync(batch.Id, "admin", default);
            var result = await fixture.Cleanup.RequiredAsync(batch.Id, default);
            Assert.IsTrue(result.Targets.Single().Actions.All(action => action.Status == "skipped" && action.AttemptedAt is null));
        }
        Assert.AreEqual(0, fixture.Plex.Deletes);
        Assert.AreEqual(0, fixture.Sonarr.SelectiveUnmonitors);
        Assert.IsTrue((await fixture.Store.ReadAllAsync<SourceItem>()).All(source => source.Available));
    }

    [TestMethod]
    public async Task KnownSeriesPolicyFailureBlocksOlderEpisodeBeforeDraftOrProviderActions()
    {
        await using var fixture = new TestFixture();
        var root = await SeedAsync(fixture);
        await fixture.Store.WriteAsync(new PlayEvent { Id = "recent", ConnectionId = "plex", MediaServerConnectionId = "plex", ExternalItemId = "ep2", ExternalUserId = "someone", StartedAt = fixture.Now.AddDays(-2), Evidence = EvidenceKind.NativeHistory });
        Assert.IsFalse((await fixture.Cleanup.PreviewAsync(new() { IncludeNeverPlayed = true })).Single().Eligible);
        var key = CleanupScopes.Key(root, 1, 1);
        var candidate = (await fixture.Cleanup.PreviewSelectionsAsync(new() { IncludeNeverPlayed = true }, [key], default)).Single();
        Assert.IsFalse(candidate.Eligible);
        Assert.AreEqual(true, candidate.Eligibility.PolicyEligible, "The selected episode's own facts remain separate from the ancestor failure.");
        Assert.AreEqual(false, candidate.Eligibility.AncestorPolicyEligible);
        Assert.IsTrue(candidate.Eligibility.AncestorReasons.Any(reason => reason.ScopeKey == root && reason.Code == CleanupPolicyFailure.PlayedRecently));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Cleanup.CreateAsync("Blocked descendant", new() { IncludeNeverPlayed = true }, [key], "admin", default));
        Assert.AreEqual(0, fixture.Plex.Deletes);
        Assert.IsTrue((await fixture.Store.ReadAsync<SourceItem>(Identity.For("plex", "ep1")))!.Available);
        Assert.IsTrue((await fixture.Store.ReadAsync<SourceItem>(Identity.For("plex", "ep2")))!.Available);
        Assert.IsTrue((await fixture.Store.ReadAsync<SourceItem>(Identity.For("plex", "show")))!.Available);
    }

    [TestMethod]
    public async Task AncestorPolicyCanChangeAfterDraftWithoutChangingTheSelectedEpisodeFingerprint()
    {
        await using var fixture = new TestFixture();
        var root = await SeedAsync(fixture);
        var key = CleanupScopes.Key(root, 1, 1);
        var policy = new CleanupPolicy { IncludeNeverPlayed = true };
        var before = (await fixture.Cleanup.PreviewSelectionsAsync(policy, [key], default)).Single();
        var batch = await fixture.Cleanup.CreateAsync("Initially eligible", policy, [key], "admin", default);
        await fixture.Store.WriteAsync(new PlayEvent
        {
            Id = "new-sibling-play",
            ExternalEventId = "new-sibling-play",
            ConnectionId = "plex",
            MediaServerConnectionId = "plex",
            ExternalItemId = "ep2",
            ExternalUserId = "someone",
            StartedAt = fixture.Now.AddMinutes(-2),
            Evidence = EvidenceKind.NativeHistory
        });
        var after = (await fixture.Cleanup.PreviewSelectionsAsync(policy, [key], default)).Single();
        Assert.AreEqual(before.Metrics.Item.Fingerprint, after.Metrics.Item.Fingerprint);
        Assert.AreEqual(false, after.Eligibility.AncestorPolicyEligible);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Workflow.StartNoticesAsync(batch.Id, "admin", default, 0));
        Assert.AreEqual(0, fixture.Plex.Deletes);
    }

    [TestMethod]
    public async Task FrozenSeasonRejectsNewMembersButUnrelatedSeasonDoesNotChangeAnEpisodeFingerprint()
    {
        await using var fixture = new TestFixture();
        var root = await SeedAsync(fixture);
        var policy = new CleanupPolicy { IncludeNeverPlayed = true };
        var season = CleanupScopes.Key(root, 1);
        var episode = CleanupScopes.Key(root, 1, 1);
        var before = (await fixture.Cleanup.PreviewSelectionsAsync(policy, [season, episode], default)).ToDictionary(candidate => candidate.Metrics.Item.Key);
        var extra = fixture.Plex.Verified[1] with { Id = Identity.For("plex", "extra"), ExternalId = "extra", EpisodeNumber = 9, Files = [new("/movies/Harbor/extra.mkv", 500)] };
        await fixture.Store.WriteAsync(extra);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Cleanup.CreateAsync("Stale", policy, [season], "admin", default,
            new Dictionary<string, string> { [season] = before[season].Metrics.Item.Fingerprint }));
        var after = (await fixture.Cleanup.PreviewSelectionsAsync(policy, [episode], default)).Single();
        Assert.AreEqual(before[episode].Metrics.Item.Fingerprint, after.Metrics.Item.Fingerprint);
        var batch = await ReadyAsync(fixture, [season]);
        await fixture.Store.WriteAsync(extra with { Id = Identity.For("plex", "newer"), ExternalId = "newer", EpisodeNumber = 10, Files = [new("/movies/Harbor/newer.mkv", 500)] });
        fixture.Plex.Snapshot = new() { CatalogComplete = true, Items = [.. await fixture.Store.ReadAllAsync<SourceItem>()] };
        var review = await fixture.PrepareCleanupReviewAsync(batch.Id, default);
        Assert.IsFalse(review.Items.Single().Eligible);
        Assert.AreEqual(0, fixture.Plex.Deletes);
    }

    [TestMethod]
    public async Task SharedMultiEpisodeFilesBlockSubsetAndOneWholeSeasonActionRetainsExactClosure()
    {
        await using var fixture = new TestFixture();
        var root = await SeedAsync(fixture, 2);
        var episode = fixture.Plex.Verified[2] with { Files = fixture.Plex.Verified[1].Files };
        await fixture.Store.WriteAsync(episode);
        fixture.Plex.Verified[2] = episode;
        fixture.Plex.Snapshot = new() { CatalogComplete = true, Items = [.. fixture.Plex.Verified] };
        var subset = (await fixture.Cleanup.PreviewSelectionsAsync(new() { IncludeNeverPlayed = true }, [CleanupScopes.Key(root, 1, 1)], default)).Single();
        Assert.IsFalse(subset.Eligible);
        Assert.IsTrue(subset.Reasons.Any(reason => reason.Contains("unselected")));
        var batch = await ReadyAsync(fixture, [CleanupScopes.Key(root, 1)]);
        await fixture.ExecuteReviewedAsync(batch.Id, "admin", default);
        Assert.AreEqual(1, fixture.Plex.Deletes);
        Assert.IsTrue(fixture.Plex.DeletedIds.All(id => id != "show"));
        Assert.IsFalse((await fixture.Store.ReadAsync<SourceItem>(episode.Id))!.Available);
        Assert.IsTrue((await fixture.Store.ReadAsync<SourceItem>(fixture.Plex.Verified[0].Id))!.Available);
    }

    [TestMethod]
    public async Task ParentProtectionAndKeepAreInheritedAndOverlappingSelectionsAreRejected()
    {
        await using var fixture = new TestFixture();
        var root = await SeedAsync(fixture);
        var key = CleanupScopes.Key(root, 1, 1);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Cleanup.CreateAsync("Overlap", new() { IncludeNeverPlayed = true }, [root, key], "admin", default));
        await fixture.Store.WriteAsync(new KeepRequest { Id = "keep", ItemKey = root, Status = "pending" });
        Assert.IsTrue((await fixture.Cleanup.PreviewSelectionsAsync(new() { IncludeNeverPlayed = true }, [key], default)).Single().Reasons.Contains("Pending keep request"));
        await fixture.Store.WriteAsync(new Protection { Id = "rule", ItemKey = root, Name = "Entire series" });
        Assert.IsTrue((await fixture.Cleanup.PreviewSelectionsAsync(new() { IncludeNeverPlayed = true }, [key], default)).Single().Reasons.Any(reason => reason.Contains("Entire series")));
    }

    [TestMethod]
    public async Task UnrelatedUnverifiedSiblingDoesNotBlockACompleteKnownEpisodeFile()
    {
        await using var fixture = new TestFixture();
        var root = await SeedAsync(fixture);
        await fixture.Store.WriteAsync(Connection(fixture, "plex") with { SharedMediaGroupId = "reviewed-group" });
        var unknown = fixture.Plex.Verified[2] with { SeasonNumber = null, EpisodeNumber = null, ItemDeletionVerified = false };
        await fixture.Store.WriteAsync(unknown);
        fixture.Plex.Verified[2] = unknown;
        fixture.Plex.Snapshot = new() { CatalogComplete = true, Items = [.. fixture.Plex.Verified] };
        Assert.IsFalse((await fixture.Catalog.ReadAsync()).Titles.Single().SharedAssetsVerified);
        var key = CleanupScopes.Key(root, 1, 1);
        Assert.IsTrue((await fixture.Cleanup.PreviewSelectionsAsync(new() { IncludeNeverPlayed = true }, [key], default)).Single().Eligible);
        var hierarchy = await new SqliteTvHierarchyQueries(fixture.DatabasePath).ReadAsync(root, 1, true,
            new() { Search = "Episode 1" }, new() { IncludeNeverPlayed = true }, default);
        Assert.IsTrue(hierarchy.Items.Single().Candidate.Eligible);

        var batch = await ReadyAsync(fixture, [key]);
        await fixture.ExecuteReviewedAsync(batch.Id, "admin", default);

        CollectionAssert.AreEqual(new[] { "ep1" }, fixture.Plex.DeletedIds);
        Assert.IsTrue((await fixture.Store.ReadAsync<SourceItem>(unknown.Id))!.Available);
    }

    [TestMethod]
    public async Task CancellationAfterClaimedEpisodeStopsSiblingWithoutRetiringItOrTheParent()
    {
        await using var fixture = new TestFixture();
        var root = await SeedAsync(fixture);
        var batch = await ReadyAsync(fixture, [CleanupScopes.Key(root, 1, 1), CleanupScopes.Key(root, 1, 2)]);
        fixture.Plex.Delete = async _ => await fixture.Workflow.CancelAsync(batch.Id, "admin", default);
        await fixture.ExecuteReviewedAsync(batch.Id, "admin", default);
        Assert.AreEqual(1, fixture.Plex.Deletes);
        Assert.IsTrue((await fixture.Store.ReadAsync<SourceItem>(Identity.For("plex", "ep2")))!.Available);
        Assert.IsTrue((await fixture.Store.ReadAsync<SourceItem>(Identity.For("plex", "show")))!.Available);
        Assert.AreEqual(BatchStatus.Cancelled, (await fixture.Cleanup.RequiredAsync(batch.Id, default)).Status);
        await fixture.Cleanup.RecoverAsync(default);
        Assert.AreEqual(1, fixture.Plex.Deletes);
    }

    [TestMethod]
    public async Task HierarchyUsesBoundedStableGroupsAndCertifiesMembershipIndependentOfSearchPage()
    {
        await using var fixture = new TestFixture();
        var root = await SeedAsync(fixture, 30);
        var queries = new SqliteTvHierarchyQueries(fixture.DatabasePath);
        var seasons = await queries.ReadAsync(root, null, false, new() { PageSize = 1 }, new() { IncludeNeverPlayed = true }, default);
        Assert.AreEqual(30, seasons.Items.Single().EpisodeCount);
        Assert.AreEqual(30, seasons.Items.Single().EpisodeKeys.Length);
        var first = await queries.ReadAsync(root, 1, true, new() { PageSize = 12 }, new() { IncludeNeverPlayed = true }, default);
        Assert.AreEqual(12, first.Items.Length);
        Assert.IsTrue(first.HasMore);
        var second = await queries.ReadAsync(root, 1, true, new() { PageSize = 12, Cursor = first.NextCursor }, new() { IncludeNeverPlayed = true }, default);
        Assert.AreEqual(0, first.Items.Select(node => node.Key).Intersect(second.Items.Select(node => node.Key)).Count());
        await Assert.ThrowsExceptionAsync<ReportingException>(() => queries.ReadAsync(root, 2, true, new() { PageSize = 12, Cursor = first.NextCursor }, new() { IncludeNeverPlayed = true }, default));
        var exact = await queries.ReadAsync(root, 1, true, new() { Search = "Episode 30", PageSize = 1 }, new() { IncludeNeverPlayed = true }, default);
        Assert.AreEqual(30, exact.Items.Single().EpisodeNumber);
        Assert.AreEqual(30, (await queries.MembershipAsync(root, 1, null, default)).Length);
    }
    [TestMethod]
    public async Task SelectiveUnmonitorUsesReviewedLeafPlanAndCancellationPreventsDeletion()
    {
        await using var fixture = new TestFixture();
        var root = await SeedAsync(fixture);
        await fixture.Store.WriteAsync(Connection(fixture, "plex") with { UnmonitorBeforeDelete = true });
        await fixture.Store.WriteAsync(Connection(fixture, "sonarr", ProviderKind.Sonarr) with { MediaServerConnectionId = "plex" });
        var batch = await ReadyAsync(fixture, [CleanupScopes.Key(root, 1, 1)]);
        var review = await fixture.PrepareCleanupReviewAsync(batch.Id, default);
        var monitoring = review.Items.Single().Actions.Single(action => action.Kind == "unmonitor");
        Assert.IsNotNull(monitoring.EpisodeMonitoring);
        CollectionAssert.AreEqual(new[] { 1 }, monitoring.EpisodeMonitoring.EpisodeIds);
        Assert.AreEqual(Identity.For("plex", "show"), monitoring.ParentSourceItemId);
        await fixture.Workflow.QueueExecutionAsync(batch.Id, review.Id, "admin", default);
        fixture.Sonarr.Unmonitor = async _ => await fixture.Workflow.CancelAsync(batch.Id, "admin", default);
        await fixture.Cleanup.ExecuteAsync(batch.Id, "admin", default);
        Assert.AreEqual(1, fixture.Sonarr.SelectiveUnmonitors);
        Assert.AreEqual(0, fixture.Plex.Deletes);
        var result = await fixture.Cleanup.RequiredAsync(batch.Id, default);
        Assert.AreEqual("succeeded", result.Targets.Single().Actions[0].Status);
        Assert.AreEqual("skipped", result.Targets.Single().Actions[1].Status);
        Assert.IsTrue((await fixture.Store.ReadAsync<SourceItem>(Identity.For("plex", "ep1")))!.Available);
    }

    [TestMethod]
    public async Task ChangedManagerEpisodeAddressAfterFinalConsentStopsEveryMutation()
    {
        await using var fixture = new TestFixture();
        var root = await SeedAsync(fixture);
        await fixture.Store.WriteAsync(Connection(fixture, "plex") with { UnmonitorBeforeDelete = true });
        await fixture.Store.WriteAsync(Connection(fixture, "sonarr", ProviderKind.Sonarr) with { MediaServerConnectionId = "plex" });
        var batch = await ReadyAsync(fixture, [CleanupScopes.Key(root, 1, 1)]);
        await fixture.PrepareExecutionAsync(batch.Id);
        fixture.Sonarr.EpisodeMappingFingerprint = "changed";
        await fixture.Cleanup.ExecuteAsync(batch.Id, "admin", default);
        Assert.AreEqual(0, fixture.Sonarr.Unmonitors);
        Assert.AreEqual(0, fixture.Plex.Deletes);
    }

    [TestMethod]
    public async Task UnprovenFreshLibraryStopsBeforeSelectiveUnmonitorOrDeletionAndKeepsCapturedSources()
    {
        await using var fixture = new TestFixture();
        var root = await SeedAsync(fixture);
        await fixture.Store.WriteAsync(Connection(fixture, "plex") with { UnmonitorBeforeDelete = true });
        await fixture.Store.WriteAsync(Connection(fixture, "sonarr", ProviderKind.Sonarr) with { MediaServerConnectionId = "plex" });
        var batch = await ReadyAsync(fixture, [CleanupScopes.Key(root, 1, 1)]);
        await fixture.PrepareExecutionAsync(batch.Id);
        fixture.Plex.VerificationFailure = new ReportingException("Fresh library membership was not proven. Resync and review this plan.", 409);

        await fixture.Cleanup.ExecuteAsync(batch.Id, "admin", default);

        Assert.AreEqual(0, fixture.Sonarr.Unmonitors);
        Assert.AreEqual(0, fixture.Plex.Deletes);
        var result = await fixture.Cleanup.RequiredAsync(batch.Id, default);
        Assert.IsTrue(result.Targets.Single().Actions.All(action => action.Status == "skipped" && action.AttemptedAt is null));
        StringAssert.Contains(result.Targets.Single().Result!, "library membership");
        Assert.IsTrue((await fixture.Store.ReadAllAsync<SourceItem>()).All(source => source.Available));
    }

    [TestMethod]
    public async Task OneWatchedChildCannotCertifyUnwatchedSeasonMembersAndSpecialsStayDistinctFromUnknown()
    {
        await using var fixture = new TestFixture();
        var root = await SeedAsync(fixture);
        await fixture.Store.WriteAsync(new PlayEvent { Id = "old", ConnectionId = "plex", MediaServerConnectionId = "plex", ExternalItemId = "ep1", ExternalUserId = "one", Evidence = EvidenceKind.NativeHistory, StartedAt = fixture.Now.AddYears(-2) });
        var policy = new CleanupPolicy { IncludeNeverPlayed = false };
        var season = (await fixture.Cleanup.PreviewSelectionsAsync(policy, [CleanupScopes.Key(root, 1)], default)).Single();
        Assert.IsFalse(season.Eligible);
        Assert.AreEqual(false, season.Eligibility.PolicyEligible);
        var child = (await fixture.Cleanup.PreviewSelectionsAsync(policy, [CleanupScopes.Key(root, 1, 1)], default)).Single();
        Assert.IsFalse(child.Eligible);
        Assert.AreEqual(false, child.Eligibility.AncestorPolicyEligible);
        var special = fixture.Plex.Verified[1] with { Id = Identity.For("plex", "special"), ExternalId = "special", SeasonNumber = 0, Files = [new("/movies/Harbor/special.mkv", 1000)] };
        var unknown = special with { Id = Identity.For("plex", "unknown"), ExternalId = "unknown", SeasonNumber = null, EpisodeNumber = null, ItemDeletionVerified = false, Files = [new("/movies/Harbor/unknown.mkv", 1000)] };
        await fixture.Store.WriteManyAsync(new[] { special, unknown });
        var queries = new SqliteTvHierarchyQueries(fixture.DatabasePath);
        var seasons = await queries.ReadAsync(root, null, false, new() { ShowBlocked = true }, policy, default);
        Assert.IsTrue(seasons.Items.Any(node => node.SeasonNumber == 0 && node.Complete));
        Assert.IsTrue(seasons.Items.Any(node => node.SeasonNumber is null && !node.Complete && !node.Candidate.Eligible));
        Assert.IsFalse(seasons.Items.Single(node => node.SeasonNumber == 1).Candidate.Eligible);
        CollectionAssert.AreEqual(new[] { special.Id }, await queries.MembershipAsync(root, 0, null, default));
    }

    [TestMethod]
    public async Task IndependentSiblingDeletesKeepTheParentAndUnselectedLibraryCopies()
    {
        await using var fixture = new TestFixture();
        var root = await SeedAsync(fixture);
        var secondRoot = fixture.Plex.Verified[0] with { Id = Identity.For("plex", "second-show"), ExternalId = "second-show", LibraryId = "other-tv" };
        var secondLeaf = fixture.Plex.Verified[1] with { Id = Identity.For("plex", "second-leaf"), ExternalId = "second-leaf", SeriesExternalId = "second-show", LibraryId = "other-tv", Files = [new("/movies/second/ep1.mkv", 1000)] };
        await fixture.Store.WriteManyAsync(new[] { secondRoot, secondLeaf });
        await fixture.Catalog.ReconcileAsync();
        fixture.Plex.Verified = [.. fixture.Plex.Verified, secondRoot, secondLeaf];
        fixture.Plex.Snapshot = new() { CatalogComplete = true, Items = [.. fixture.Plex.Verified] };
        var policy = new CleanupPolicy { IncludeNeverPlayed = true, LibraryIds = ["plex:tv"] };
        var keys = new[] { CleanupScopes.Key(root, 1, 1), CleanupScopes.Key(root, 1, 2) };
        var batch = await fixture.Cleanup.CreateAsync("Two exact siblings", policy, keys, "admin", default);
        Assert.IsTrue(batch.Targets.All(target => target.LibraryIds.SequenceEqual(new[] { "plex:tv" })));
        await fixture.Workflow.StartNoticesAsync(batch.Id, "admin", default, 0);
        await fixture.Workflow.ConfirmNoticesAsync(batch.Id, "admin", default);
        fixture.Plex.Delete = _ =>
        {
            fixture.Plex.Verified = fixture.Plex.Verified.Where(item => !fixture.Plex.DeletedIds.Contains(item.ExternalId)).ToArray();
            return Task.CompletedTask;
        };
        await fixture.ExecuteReviewedAsync(batch.Id, "admin", default);
        CollectionAssert.AreEqual(new[] { "ep1", "ep2" }, fixture.Plex.DeletedIds);
        Assert.IsTrue((await fixture.Store.ReadAsync<SourceItem>(secondLeaf.Id))!.Available);
        Assert.IsTrue((await fixture.Store.ReadAsync<SourceItem>(secondRoot.Id))!.Available);
        Assert.IsTrue((await fixture.Store.ReadAsync<SourceItem>(Identity.For("plex", "ep3")))!.Available);
    }

    [TestMethod]
    public async Task FiniteScopeOverTwoHundredHasCompleteProofWhileMovedLeafLibraryRemainsBlocked()
    {
        await using var fixture = new TestFixture();
        var root = await SeedAsync(fixture, 201);
        var key = CleanupScopes.Key(root, 1);
        var policy = new CleanupPolicy { IncludeNeverPlayed = true };
        var preview = (await fixture.Cleanup.PreviewSelectionsAsync(policy, [key], default)).Single();
        Assert.IsTrue(preview.Eligible, string.Join("; ", preview.Reasons));
        Assert.AreEqual(201, preview.Metrics.Item.EpisodeCount);
        var query = new SqliteTvHierarchyQueries(fixture.DatabasePath);
        var page = await query.ReadAsync(root, null, false, new(), policy, default);
        var proof = page.Items.Single();
        Assert.IsTrue(proof.Complete);
        Assert.AreEqual(201, proof.EpisodeKeys.Length);
        Assert.AreEqual(201, proof.EpisodeFingerprints.Count);
        Assert.AreEqual(201, proof.EpisodeAssets.Count);
        var batch = await fixture.Cleanup.CreateAsync("Complete finite scope", policy, [key], "admin", default,
            new Dictionary<string, string> { [key] = proof.Candidate.Metrics.Item.Fingerprint });
        Assert.AreEqual(201, batch.Targets.Single().EpisodeSourceItemIds.Length);
        await fixture.Workflow.CancelAsync(batch.Id, "admin", default);
        var leaf = fixture.Plex.Verified[1];
        await fixture.Store.WriteAsync(leaf with { LibraryId = "moved" });
        Assert.IsFalse((await fixture.Cleanup.PreviewSelectionsAsync(policy, [CleanupScopes.Key(root, 1, 1)], default)).Single().Eligible);
        Assert.AreEqual(0, fixture.Plex.Deletes);
        Assert.AreEqual(0, fixture.Sonarr.Unmonitors);
    }

    [TestMethod]
    public async Task MoreThanTwoHundredMoviesAndMixedFiniteScopesCommitEveryExactTarget()
    {
        await using var app = new PublicNoticeWebFixture();
        await app.StartAsync();
        var fixture = app.Data;
        var root = await SeedAsync(fixture, 202);
        var movies = Enumerable.Range(0, 201).Select(index => fixture.Movie("plex", "movie-" + index, "movie-" + index) with
        {
            Files = [new MediaFile("/movies/independent-" + index + ".mkv", 1000)]
        }).ToArray();
        await fixture.Store.WriteManyAsync(movies);
        await fixture.Catalog.ReconcileAsync();
        var movieKeys = (await fixture.Catalog.ReadCatalogAsync()).Titles.Where(title => title.Kind == MediaKind.Movie).Select(title => title.Key).ToArray();
        var policy = new CleanupPolicy { IncludeNeverPlayed = true };
        var keys = movieKeys.Concat(Enumerable.Range(1, 202).Select(number => CleanupScopes.Key(root, 1, number))).ToArray();
        using var previewResponse = await app.PostAsync("api/v1/cleanup/selections/preview", new { policy, itemKeys = keys });
        Assert.AreEqual(HttpStatusCode.OK, previewResponse.StatusCode);
        var preview = await fixture.Cleanup.PreviewSelectionsAsync(policy, keys, default);
        Assert.AreEqual(403, preview.Length);
        Assert.IsTrue(preview.All(candidate => candidate.Eligible), string.Join("; ", preview.SelectMany(candidate => candidate.Reasons)));
        var fingerprints = preview.ToDictionary(candidate => candidate.Metrics.Item.Key, candidate => candidate.Metrics.Item.Fingerprint);
        var wrong = new Dictionary<string, string>(fingerprints) { [keys[^1]] = "stale" };
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Cleanup.CreateAsync("Stale", policy, keys, "admin", default, wrong));
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<CleanupBatch>()).Length);
        using var created = await app.PostAsync("api/v1/cleanup/batches", new { name = "All explicit targets", policy, itemKeys = keys, scopeFingerprints = fingerprints });
        Assert.AreEqual(HttpStatusCode.OK, created.StatusCode, await created.Content.ReadAsStringAsync());
        var batch = (await created.Content.ReadFromJsonAsync<CleanupBatch>(ModelJson.Options))!;
        CollectionAssert.AreEquivalent(keys, batch.Targets.Select(target => target.ItemKey).ToArray());
        Assert.AreEqual(202, batch.Targets.Sum(target => target.EpisodeSourceItemIds.Length));
        Assert.AreEqual(0, fixture.Plex.Deletes);
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

    [TestMethod]
    public async Task PartialNoticesMatchStoredSeasonRequestsWithoutInventingEpisodeRequests()
    {
        await using var fixture = new TestFixture();
        var root = await SeedAsync(fixture);
        await fixture.Store.WriteAsync(Connection(fixture, "seerr", ProviderKind.Seerr));
        var person = new Person { Id = "person", Name = "Alex", ReportEnabled = true, LibraryAccessConfirmed = true, AllowedLibraryIds = ["*"] };
        await fixture.Store.WriteAsync(person);
        await fixture.Store.WriteAsync(new ExternalUser { Id = Identity.For("seerr", "one"), ConnectionId = "seerr", ExternalId = "one", PersonId = person.Id });
        var request = new MediaRequest { Id = "request", ConnectionId = "seerr", ExternalUserId = "one", Kind = MediaKind.Series, TvdbId = "123", Seasons = [2] };
        await fixture.Store.WriteAsync(request);
        var batch = await fixture.Cleanup.CreateAsync("Scoped notice", new() { IncludeNeverPlayed = true }, [CleanupScopes.Key(root, 1, 1)], "admin", default);
        var unrelated = ReportService.Build(batch, person, await fixture.Catalog.ReadAsync());
        Assert.AreEqual(0, unrelated.Requested.Length);
        Assert.AreEqual(1, unrelated.Other.Length);
        StringAssert.Contains(unrelated.Other.Single().RequestContext!, "no episode-specific request");
        await fixture.Store.WriteAsync(request with { Seasons = [1] });
        var related = ReportService.Build(batch, person, await fixture.Catalog.ReadAsync());
        Assert.AreEqual(1, related.Requested.Length);
        Assert.AreEqual(1, related.Requested.Single().EpisodeLabels.Length);
        Assert.AreEqual(batch.Revision, related.BatchRevision);
        Assert.AreEqual(batch.Name, related.BatchName);
    }

}
