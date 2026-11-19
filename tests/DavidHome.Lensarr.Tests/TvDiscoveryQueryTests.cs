using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class TvDiscoveryQueryTests
{
    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ExplicitSeasonIntersectsSearchBeforePagingAndBindsCursor(bool cleanup)
    {
        await using var fixture = new TestFixture();
        var seed = await TvBrowseFixture.SeedAsync(fixture, 2, 65);
        var query = new SqliteTvDiscoveryQueries(fixture.DatabasePath);
        var policy = cleanup ? new CleanupPolicy { IncludeNeverPlayed = true } : null;
        var request = new ListingRequest { TitleKey = seed.Roots[0], Season = "1", PageSize = 2 };
        var first = await query.ReadAsync("episodes", request, policy, default);
        Assert.AreEqual(30L, first.TotalCount);
        Assert.AreEqual(2, first.Items.Length);
        Assert.IsTrue(first.HasMore);
        Assert.IsTrue(first.Items.All(hit => hit.SeasonNumber == 1 && hit.RootKey == seed.Roots[0]));
        var next = await query.ReadAsync("episodes", request with { Cursor = first.NextCursor }, policy, default);
        Assert.AreEqual(30L, next.TotalCount);
        Assert.IsFalse(next.Items.Any(hit => first.Items.Any(previous => hit.Key == previous.Key)));
        foreach (var season in new string?[] { null, "0", "unknown", "2" })
        {
            await Assert.ThrowsExceptionAsync<ReportingException>(() => query.ReadAsync("episodes",
                request with { Season = season, Cursor = first.NextCursor }, policy, default));
        }
        var specials = await query.ReadAsync("episodes", request with { Season = "0" }, policy, default);
        Assert.AreEqual(30L, specials.TotalCount);
        Assert.IsTrue(specials.Items.All(hit => hit.SeasonNumber == 0));
        var unknown = await query.ReadAsync("episodes", request with { Season = "unknown" }, policy, default);
        Assert.AreEqual(cleanup ? 0L : 1L, unknown.TotalCount);
        var shownUnknown = await query.ReadAsync("episodes", request with { Season = "unknown", ShowBlocked = true }, policy, default);
        Assert.IsNull(shownUnknown.Items.Single().SeasonNumber);
        if (cleanup)
        {
            Assert.IsFalse(shownUnknown.Items.Single().CanReview);
        }
        var unknownSeries = await query.ReadAsync("series", request with { TitleKey = null, Season = "unknown" }, policy, default);
        Assert.AreEqual(1L, unknownSeries.TotalCount);
        Assert.AreEqual(seed.Roots[0], unknownSeries.Items.Single().Key);
        var all = await query.ReadAsync("episodes", request with { Season = null }, policy, default);
        Assert.AreEqual(cleanup ? 65L : 66L, all.TotalCount);
        var conflict = await query.ReadAsync("episodes", request with { Search = "s2e3" }, policy, default);
        Assert.AreEqual(0L, conflict.TotalCount);
        Assert.AreEqual(0, conflict.Items.Length);
        var conflictingSeries = await query.ReadAsync("series", request with { Search = "season2" }, policy, default);
        Assert.AreEqual(0L, conflictingSeries.TotalCount);
        var matching = await query.ReadAsync("episodes", request with { Search = "s1e3" }, policy, default);
        Assert.AreEqual(1L, matching.TotalCount);
        Assert.AreEqual(CleanupScopes.Key(seed.Roots[0], 1, 3), matching.Items.Single().Key);
        var wrongCopy = await query.ReadAsync("episodes", request with
        {
            SourceItemId = seed.Episodes.First(e => e.SeasonNumber == 2 && e.SeriesExternalId == "show-0").Id
        }, policy, default);
        Assert.AreEqual(0L, wrongCopy.TotalCount);
        var wrongRootCopy = await query.ReadAsync("series", request with
        {
            SourceItemId = seed.Episodes.First(e => e.SeasonNumber == 2 && e.SeriesExternalId == "show-0").Id
        }, policy, default);
        Assert.AreEqual(0L, wrongRootCopy.TotalCount);
        foreach (var invalid in new[] { "-1", "invalid", "2147483648" })
        {
            await Assert.ThrowsExceptionAsync<ReportingException>(() => query.ReadAsync("episodes", request with { Season = invalid }, policy, default));
        }
    }

    [TestMethod]
    public async Task CapturedLibraryAncestorPolicyRetainsValidatedActivityFromUnavailableEpisode()
    {
        await using var fixture = new TestFixture();
        var seed = await TvBrowseFixture.SeedAsync(fixture, 1, 2, unknown: false);
        var unavailable = seed.Episodes[0];
        await fixture.Store.WriteAsync(new PlayEvent
        {
            Id = "retained-play",
            ExternalEventId = "retained-play",
            ConnectionId = "plex",
            MediaServerConnectionId = "plex",
            ExternalItemId = unavailable.ExternalId,
            ExternalUserId = "viewer",
            StartedAt = fixture.Now.AddDays(-1),
            Evidence = EvidenceKind.NativeHistory
        });
        await fixture.Store.WriteAsync(unavailable with { Available = false });
        var policy = new CleanupPolicy { IncludeNeverPlayed = true, LibraryIds = ["plex:tv"] };
        var query = new SqliteTvDiscoveryQueries(fixture.DatabasePath);
        var hidden = await query.ReadAsync("episodes", new(), policy, default);
        Assert.AreEqual(0L, hidden.TotalCount);
        var shown = await query.ReadAsync("episodes", new() { ShowBlocked = true }, policy, default);
        Assert.AreEqual(1L, shown.TotalCount, "Only current membership is browsed, while parent policy retains validated historical evidence.");
        Assert.AreEqual(false, shown.Items.Single().Eligibility.AncestorPolicyEligible);
        var admission = (await fixture.Cleanup.PreviewSelectionsAsync(policy, [shown.Items.Single().Key], default)).Single();
        Assert.AreEqual(false, admission.Eligibility.AncestorPolicyEligible);
        Assert.IsFalse(admission.Eligible);
    }

    [TestMethod]
    public async Task CapturedLibraryServerAndCopyScopesIntersectBeforeCountsAndKeepRootCounters()
    {
        await using var fixture = new TestFixture();
        var seed = await TvBrowseFixture.SeedAsync(fixture, 1, 3, mirrors: true, unknown: false);
        var query = new SqliteTvDiscoveryQueries(fixture.DatabasePath);
        var policy = new CleanupPolicy { IncludeNeverPlayed = true, LibraryIds = ["plex:tv"] };
        var wrongServer = await query.ReadAsync("episodes", new() { MediaServerId = "jf" }, policy, default);
        Assert.AreEqual(0L, wrongServer.TotalCount);
        var wrongCopy = await query.ReadAsync("episodes", new() { SourceItemId = seed.Episodes.First(e => e.ConnectionId == "jf").Id }, policy, default);
        Assert.AreEqual(0L, wrongCopy.TotalCount);
        var selected = await query.ReadAsync("episodes", new() { MediaServerId = "plex", PageSize = 1 }, policy, default);
        Assert.AreEqual(0L, selected.TotalCount, "Unselected mirrored copies still own the same files.");
        var restricted = await query.ReadAsync("episodes", new() { MediaServerId = "plex", PageSize = 1, ShowBlocked = true }, policy, default);
        Assert.AreEqual(3L, restricted.TotalCount);
        Assert.AreEqual(1, restricted.Items.Single().SourceCount);
        Assert.IsFalse(restricted.Items.Single().CanReview);
        var current = (await fixture.Cleanup.PreviewSelectionsAsync(policy, [restricted.Items.Single().Key], default)).Single();
        Assert.IsFalse(current.Eligible, "Prepared list and authoritative admission must agree about file closure.");
        await fixture.Store.WriteAsync(new UsageCounter
        {
            Id = "series-counter",
            ConnectionId = "plex",
            ExternalItemId = "show-0",
            PlayCount = 4,
            LastPlayedAt = fixture.Now.AddDays(-1),
            ObservedAt = fixture.Now
        });
        var blocked = await query.ReadAsync("episodes", new(), policy, default);
        Assert.AreEqual(0L, blocked.TotalCount, "A parent counter on the selected library must not disappear because it has no leaf source row.");
        var shown = await query.ReadAsync("episodes", new() { ShowBlocked = true }, policy, default);
        Assert.IsTrue(shown.Items.All(hit => hit.Eligibility.AncestorPolicyEligible == false));
        var legacy = await new SqliteTvBrowseQueries(fixture.DatabasePath).ReadAsync("episodes", null, new(), policy, default);
        Assert.AreEqual(0L, legacy.TotalCount);
        var hierarchy = await new SqliteTvHierarchyQueries(fixture.DatabasePath).ReadAsync(seed.Roots[0], 0, true, new(), policy, default);
        Assert.AreEqual(0, hierarchy.Items.Length);
        var cert = await new SqliteTvBrowseQueries(fixture.DatabasePath).ReviewAsync(seed.Roots[0], shown.Items[0].Key, shown.Revision, policy, default);
        Assert.IsFalse(cert.Node.Candidate.Eligible);
        Assert.AreEqual(false, cert.Node.Candidate.Eligibility.AncestorPolicyEligible);
    }

    [TestMethod]
    public async Task LargePolicyPassSeasonHasCompleteUntruncatedPreparedAction()
    {
        await using var fixture = new TestFixture();
        var seed = await TvBrowseFixture.SeedAsync(fixture, 1, 501, unknown: false);
        await fixture.Store.WriteManyAsync(seed.Episodes.Select((leaf, index) => leaf with { SeasonNumber = 1, EpisodeNumber = index + 1 }));
        var policy = new CleanupPolicy { IncludeNeverPlayed = true };
        var query = new SqliteTvDiscoveryQueries(fixture.DatabasePath);
        var season = (await query.ReadAsync("seasons", new(), policy, default)).Items.Single();
        Assert.AreEqual(501, season.EpisodeCount);
        Assert.IsTrue(season.CanReview);
        Assert.IsNull(season.CanReviewReason);
        Assert.IsTrue(season.PreparedSelection!.Complete);
        Assert.AreEqual(501, season.PreparedSelection.EpisodeKeys.Length);
        Assert.AreEqual(501, season.PreparedSelection.EpisodeFingerprints.Count);
        Assert.AreEqual(501, season.PreparedSelection.EpisodeAssets.Count);
        Assert.AreEqual(true, season.Eligibility.PolicyEligible);
        var episodes = await query.ReadAsync("episodes", new() { PageSize = 1 }, policy, default);
        Assert.AreEqual(501L, episodes.TotalCount);
        Assert.IsTrue(episodes.Items.Single().CanReview);
        Assert.AreEqual(true, episodes.Items.Single().Eligibility.AncestorPolicyEligible);
        var cert = await new SqliteTvBrowseQueries(fixture.DatabasePath).ReviewAsync(seed.Roots[0], episodes.Items.Single().Key, episodes.Revision, policy, default);
        Assert.AreEqual(true, cert.Node.Candidate.Eligibility.AncestorPolicyEligible);
        Assert.IsTrue(cert.Node.Candidate.Eligible, string.Join("; ", cert.Node.Candidate.Reasons));
        Assert.IsFalse(cert.Node.Candidate.Reasons.Any(reason => reason.Contains("200", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task GlobalNormalizedSearchReturnsExactScopesAndBoundedContext()
    {
        await using var fixture = new TestFixture();
        var seed = await TvBrowseFixture.SeedAsync(fixture, 3, 70, unknown: false);
        var sources = await fixture.Store.ReadAllAsync<SourceItem>();
        await fixture.Store.WriteManyAsync(sources.Where(source => source.ExternalId == "show-0" || source.SeriesExternalId == "show-0")
            .Select(source => source with
            {
                Title = source.Kind == MediaKind.Series ? "Rick & Morty" : source.SeasonNumber == 1 && source.EpisodeNumber == 3 ? "Anatomy Park" : source.Title,
                SeriesTitle = source.Kind == MediaKind.Episode ? "Rick & Morty" : source.SeriesTitle
            }));
        var query = new SqliteTvDiscoveryQueries(fixture.DatabasePath);
        foreach (var text in new[] { "rick and morty season2", "season 2 rick & morty", "season2rickandmorty", "MORTY RICK s2", "rcik morty season2" })
        {
            var page = await query.ReadAsync("grouped", new() { Search = text, Kind = "series" }, null, default);
            Assert.AreEqual(1L, page.TotalCount, text);
            var hit = page.Items.Single();
            Assert.AreEqual(CleanupScopes.Key(seed.Roots[0], 2), hit.Key);
            Assert.AreEqual("season", hit.Kind);
            Assert.AreEqual(hit.Key, hit.Item.Item.Key);
            Assert.AreEqual(seed.Roots[0], hit.Path.Single().Key);
            StringAssert.StartsWith(hit.DisplayTitle, "Rick & Morty —");
        }
        var globalSeason = await query.ReadAsync("grouped", new() { Search = "Season1" }, null, default);
        Assert.AreEqual(3L, globalSeason.TotalCount);
        Assert.IsTrue(globalSeason.Items.All(hit => hit.Kind == "season" && hit.SeasonNumber == 1));
        foreach (var text in new[] { "rick s1e3", "Anatomy Park", "S01E03 rick", "anatomy prk" })
        {
            var episode = await query.ReadAsync("grouped", new() { Search = text, Kind = "series" }, null, default);
            Assert.AreEqual(1L, episode.TotalCount, text);
            var hit = episode.Items.Single();
            Assert.AreEqual(CleanupScopes.Key(seed.Roots[0], 1, 3), hit.Key);
            Assert.AreEqual(2, hit.Path.Length);
            Assert.AreEqual("episode", hit.Kind);
            StringAssert.Contains(hit.DisplayTitle, "S01E03 Anatomy Park");
        }
        var show = await query.ReadAsync("grouped", new() { Search = "rick mort" }, null, default);
        Assert.AreEqual(1L, show.TotalCount, "A show-only match does not expand every descendant.");
        Assert.AreEqual(seed.Roots[0], show.Items.Single().Key);
        var flat = await query.ReadAsync("episodes", new() { Search = "rick season1" }, null, default);
        Assert.AreEqual(30L, flat.TotalCount);
        Assert.IsTrue(flat.Items.All(hit => hit.Kind == "episode" && hit.SeasonNumber == 1));
    }

    [TestMethod]
    public async Task GlobalPagingFindsLateRootsWithoutArbitraryBrowseCapsAndRejectsScopeCursorReuse()
    {
        await using var fixture = new TestFixture();
        var seed = await TvBrowseFixture.SeedAsync(fixture, 220, 1, unknown: false);
        var query = new SqliteTvDiscoveryQueries(fixture.DatabasePath);
        var late = await query.ReadAsync("grouped", new() { Search = "Show 0219" }, null, default);
        Assert.AreEqual(seed.Roots[^1], late.Items.Single().Key);
        var request = new ListingRequest { Search = "Season0", PageSize = 17 };
        var seen = new HashSet<string>();
        string? cursor = null;
        do
        {
            var page = await query.ReadAsync("grouped", request with { Cursor = cursor }, null, default);
            Assert.AreEqual(220L, page.TotalCount);
            Assert.IsTrue(page.Items.Length <= 17);
            foreach (var hit in page.Items)
            {
                Assert.IsTrue(seen.Add(hit.Key));
                Assert.AreEqual(0, hit.SeasonNumber);
            }
            cursor = page.NextCursor;
        }
        while (cursor is not null);
        Assert.AreEqual(220, seen.Count);
        var first = await query.ReadAsync("grouped", request, null, default);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => query.ReadAsync("seasons", request with { Cursor = first.NextCursor }, null, default));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => query.ReadAsync("grouped", request with { Cursor = first.NextCursor, ShowBlocked = true }, null, default));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => query.ReadAsync("grouped", request with { Cursor = first.NextCursor, Kind = "movie" }, null, default));
    }

    [TestMethod]
    public async Task KnownAncestorPolicyExclusionAppliesBeforeDiscoveryCountsAndPaging()
    {
        await using var fixture = new TestFixture();
        var seed = await TvBrowseFixture.SeedAsync(fixture, 3, 3, unknown: false);
        var leaf = seed.Episodes.First(source => source.SeriesExternalId == "show-0");
        await fixture.Store.WriteAsync(new PlayEvent
        {
            Id = "recent",
            ExternalEventId = "recent",
            ConnectionId = "plex",
            MediaServerConnectionId = "plex",
            ExternalItemId = leaf.ExternalId,
            ExternalUserId = "someone",
            StartedAt = fixture.Now.AddDays(-1),
            Evidence = EvidenceKind.NativeHistory
        });
        var query = new SqliteTvDiscoveryQueries(fixture.DatabasePath);
        var policy = new CleanupPolicy { IncludeNeverPlayed = true };
        var page = await query.ReadAsync("episodes", new() { PageSize = 1 }, policy, default);
        Assert.AreEqual(6L, page.TotalCount);
        Assert.AreEqual(seed.Roots[1], page.Items.Single().RootKey);
        var blocked = await query.ReadAsync("episodes", new() { TitleKey = seed.Roots[0], ShowBlocked = true }, policy, default);
        Assert.AreEqual(3L, blocked.TotalCount);
        Assert.IsTrue(blocked.Items.All(hit => hit.Eligibility.AncestorPolicyEligible == false));
        Assert.IsTrue(blocked.Items.All(hit => hit.Eligibility.AncestorReasons.Any(reason => reason.Code == CleanupPolicyFailure.PlayedRecently)));
        var library = await query.ReadAsync("episodes", new() { TitleKey = seed.Roots[0] }, null, default);
        Assert.AreEqual(3L, library.TotalCount, "Policy-free library reads never inherit an implicit cleanup policy.");
    }
}
