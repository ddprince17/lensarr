using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class TvBrowseProjectionTests
{
    [TestMethod]
    public async Task CurrentProjectionFollowsAvailabilitySourceMovesAndConnectionChanges()
    {
        await using var fixture = new TestFixture();
        var seed = await TvBrowseFixture.SeedAsync(fixture, 2, 3, mirrors: true);
        var query = new SqliteTvBrowseQueries(fixture.DatabasePath);
        Assert.AreEqual(7L, (await query.ReadAsync("episodes", null, new(), null, default)).TotalCount);
        var first = seed.Episodes.First(e => e.SeriesExternalId == "show-0" && e.ConnectionId == "plex" && e.EpisodeNumber == 1);
        await fixture.Store.WriteAsync(first with { Title = "😀😀 %_match" });
        Assert.AreEqual(1L, (await query.ReadAsync("episodes", null, new() { Search = "😀😀" }, null, default)).TotalCount);
        Assert.AreEqual(1L, (await query.ReadAsync("episodes", null, new() { Search = "%_" }, null, default)).TotalCount);
        await fixture.Store.WriteManyAsync(seed.Episodes.Where(e => e.SeriesExternalId == "show-0" && e.EpisodeNumber == 1).Select(e => e with { Available = false }));
        Assert.AreEqual(6L, (await query.ReadAsync("episodes", null, new(), null, default)).TotalCount);
        Assert.AreEqual(0L, (await query.ReadAsync("episodes", null, new() { Search = "😀😀" }, null, default)).TotalCount);
        await fixture.Store.WriteAsync(fixture.Connection("jf", ProviderKind.Jellyfin) with { Enabled = false, ServerIdentity = "synthetic-jf" });
        var remaining = await query.ReadAsync("episodes", null, new() { PageSize = 100 }, null, default);
        Assert.IsTrue(remaining.Items.All(row => row.SourceCount == 1));
        var moved = seed.Episodes.First(e => e.SeriesExternalId == "show-0" && e.ConnectionId == "plex" && e.EpisodeNumber == 2);
        var identity = (await fixture.Store.ReadAsync<ContentIdentity>(seed.Roots[1]))!;
        await fixture.Store.CommitAsync([
            ModelJson.Change(identity with { Aliases = ["prior-root-label"] }),
            ModelJson.Change(moved with { SeriesExternalId = "show-1", SeriesTitle = "Show 0001" })
        ]);
        var oldRoot = await query.ReadAsync("episodes", "0", new() { TitleKey = seed.Roots[0] }, null, default);
        Assert.IsFalse(oldRoot.Items.Any(row => row.Metrics.Item.EpisodeNumber == 2));
        var newRoot = await query.ReadAsync("episodes", "0", new() { TitleKey = seed.Roots[1] }, null, default);
        Assert.AreEqual(2, newRoot.Items.Single(row => row.Metrics.Item.EpisodeNumber == 2).SourceCount);
        var target = newRoot.Items.Single(row => row.Metrics.Item.EpisodeNumber == 2);
        var review = await query.ReviewAsync(seed.Roots[1], target.Key, newRoot.Revision, new() { IncludeNeverPlayed = true }, default);
        Assert.IsFalse(review.Node.Candidate.Eligible, "Two provider items with the same coordinates must retain the existing ambiguity veto.");
    }

    [TestMethod]
    public async Task UnchangedStartupReusesCurrentIndexWithoutReadingDocumentsOrRawHistory()
    {
        await using var fixture = new TestFixture();
        await TvBrowseFixture.SeedAsync(fixture, 4, 120, unknown: false);
        var query = new SqliteTvBrowseQueries(fixture.DatabasePath);
        var before = await query.ReadAsync("episodes", null, new(), null, default);
        await using (var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath))
        {
            await connection.OpenAsync();
            await using var transaction = connection.BeginTransaction(deferred: true);
            using var observation = new TvQueryObservation(connection);
            await ReportingTvCatalog.EnsureAsync(connection, transaction, default);
            Assert.AreEqual(1, observation.Statements);
        }
        await fixture.Store.InitializeAsync();
        var after = await query.ReadAsync("episodes", null, new(), null, default);
        Assert.AreEqual(before.Revision, after.Revision);
        Assert.AreEqual(before.TotalCount, after.TotalCount);
        CollectionAssert.AreEqual(before.Items.Select(row => row.Key).ToArray(), after.Items.Select(row => row.Key).ToArray());
    }
}
