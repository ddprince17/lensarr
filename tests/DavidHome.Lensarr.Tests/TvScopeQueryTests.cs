using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class TvScopeQueryTests
{
    [TestMethod]
    public async Task CompleteLargeSeasonMetricsViewersFilesAndHistoryRemainIndependentOfActionLimit()
    {
        await using var fixture = new TestFixture();
        var seed = await TvBrowseFixture.SeedAsync(fixture, 2, 501, unknown: false);
        var leaves = seed.Episodes.Where(e => e.SeriesExternalId == "show-0")
            .Select((e, index) => e with { SeasonNumber = 1, EpisodeNumber = index + 1 }).ToArray();
        await fixture.Store.WriteManyAsync(leaves);
        await fixture.Store.WriteAsync(new Person { Id = "viewer", Name = "Viewer" });
        await fixture.Store.WriteAsync(new ExternalUser { Id = "account", ConnectionId = "plex", ExternalId = "user", PersonId = "viewer" });
        await fixture.Store.WriteAsync(new PlayEvent
        {
            Id = "last-episode-play",
            ExternalEventId = "last-episode-play",
            ConnectionId = "plex",
            MediaServerConnectionId = "plex",
            ExternalItemId = leaves[^1].ExternalId,
            ExternalUserId = "user",
            StartedAt = fixture.Now.AddDays(-3),
            ActiveSeconds = 1800,
            Evidence = EvidenceKind.DetailedSession
        });
        await fixture.Store.WriteAsync(new UsageCounter
        {
            Id = "root-counter",
            ConnectionId = "plex",
            ExternalItemId = "show-0",
            ExternalUserId = "user",
            PlayCount = 99,
            ObservedAt = fixture.Now
        });
        var query = new SqliteTvScopeQueries(fixture.DatabasePath);
        var root = seed.Roots[0];
        var season = CleanupScopes.Key(root, 1);
        var overview = await query.OverviewAsync(root, season, new(), default);
        Assert.AreEqual(season, overview.Item.Item.Key);
        Assert.AreEqual(501, overview.Item.Item.EpisodeCount);
        Assert.AreEqual(501000L, overview.Item.Item.EstimatedBytes);
        Assert.AreEqual(1, overview.Item.Plays);
        Assert.AreEqual(1, overview.Item.UniqueViewers);
        Assert.IsTrue(overview.Item.ProviderPlayCount is null or 0, "A root counter cannot be allocated to a season.");
        Assert.AreEqual(root, overview.Parents.Single().Key);
        var last = await query.OverviewAsync(root, CleanupScopes.Key(root, 1, 501), new(), default);
        Assert.AreEqual(1, last.Item.Plays);
        var first = await query.OverviewAsync(root, CleanupScopes.Key(root, 1, 1), new(), default);
        Assert.AreEqual(0, first.Item.Plays);
        var copy = await query.OverviewAsync(root, season, new() { SourceItemId = leaves[0].Id }, default);
        Assert.AreEqual(1, copy.Item.Item.EpisodeCount);
        Assert.AreEqual(1000L, copy.Item.Item.EstimatedBytes);
        var viewers = await query.ViewersAsync(root, season, new(), default);
        Assert.AreEqual("viewer", viewers.Items.Single().Id);
        Assert.AreEqual(1, viewers.Items.Single().Plays);
        var fileIds = new HashSet<string>();
        string? cursor = null;
        do
        {
            var files = await query.FilesAsync(root, season, null, new() { PageSize = 97, Cursor = cursor }, default);
            foreach (var file in files.Items)
            {
                Assert.IsTrue(fileIds.Add(file.SourceItemId));
                Assert.AreEqual(1, file.SeasonNumber);
            }
            cursor = files.NextCursor;
        }
        while (cursor is not null);
        Assert.AreEqual(501, fileIds.Count);
        var history = await new SqliteTvBrowseQueries(fixture.DatabasePath).ActivityAsync(root, season, "viewer", new(), default);
        Assert.AreEqual(leaves[^1].Id, history.Items.Single().SourceItemId);
        var rootHistory = await new SqliteTvBrowseQueries(fixture.DatabasePath).ActivityAsync(root, root, "viewer", new(), default);
        Assert.AreEqual("last-episode-play", rootHistory.Items.Single().Id);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => query.OverviewAsync(seed.Roots[1], season, new(), default));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => query.OverviewAsync(root, season,
            new() { SourceItemId = seed.Episodes.First(e => e.SeriesExternalId == "show-1").Id }, default));
        Assert.AreEqual(0, fixture.Plex.Deletes);
    }

    [TestMethod]
    public async Task RelatedRequestsFilterExactSeasonBeforePagingAndBindScopeCursor()
    {
        await using var fixture = new TestFixture();
        var seed = await TvBrowseFixture.SeedAsync(fixture, 1, 70, unknown: false);
        await fixture.Store.WriteAsync(fixture.Connection("seerr", ProviderKind.Seerr));
        await fixture.Store.WriteManyAsync(Enumerable.Range(0, 30).Select(i => new MediaRequest
        {
            Id = "request-" + i,
            ConnectionId = "seerr",
            ExternalId = i.ToString(),
            Kind = MediaKind.Series,
            TvdbId = "0",
            Seasons = i < 27 ? [2] : [0, 1],
            RequestedAt = fixture.Now.AddDays(-i)
        }));
        await fixture.Store.WriteAsync(new MediaRequest
        {
            Id = "unknown",
            ConnectionId = "seerr",
            Kind = MediaKind.Series,
            TvdbId = "0",
            Seasons = [],
            RequestedAt = fixture.Now
        });
        var query = new SqliteMediaRequesterQueries(fixture.DatabasePath);
        var page = await query.ReadScopeAsync(seed.Roots[0], CleanupScopes.Key(seed.Roots[0], 1, 3), new() { PageSize = 2 }, default);
        Assert.AreEqual(2, page.Requests.Items.Length);
        Assert.IsTrue(page.Requests.Items.All(r => r.Seasons.SequenceEqual(new[] { 0, 1 })));
        Assert.IsTrue(page.Requests.HasMore);
        var next = await query.ReadScopeAsync(seed.Roots[0], CleanupScopes.Key(seed.Roots[0], 1, 3),
            new() { PageSize = 2, Cursor = page.Requests.NextCursor }, default);
        Assert.AreEqual(1, next.Requests.Items.Length);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => query.ReadScopeAsync(seed.Roots[0], CleanupScopes.Key(seed.Roots[0], 2),
            new() { PageSize = 2, Cursor = page.Requests.NextCursor }, default));
    }
}
