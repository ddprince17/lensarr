using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class TvDiscoveryQueryTests
{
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
