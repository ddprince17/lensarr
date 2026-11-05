using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class TvGroupedParentTests
{
    [TestMethod]
    public async Task ExplicitParentDiscoveryFlagKeepsBlockedSeriesBeforePagingWithoutShowingBlockedMovies()
    {
        await using var fixture = new TestFixture();
        await TvBrowseFixture.SeedAsync(fixture, 2, 30, unknown: false);
        await fixture.SeedAsync(fixture.Movie("plex", "movie", "different-movie") with { Files = [new("/movies/separate/movie.mkv", 1000)] });
        var policy = new CleanupPolicy();
        var hidden = await fixture.Queries.CleanupAsync(policy, new() { PageSize = 1 });
        Assert.AreEqual(0, hidden.Items.Length);
        var first = await fixture.Queries.CleanupAsync(policy, new() { PageSize = 1, IncludeSeriesParents = true });
        Assert.AreEqual(1, first.Items.Length);
        Assert.AreEqual(MediaKind.Series, first.Items[0].Metrics.Item.Kind);
        Assert.IsFalse(first.Items[0].Eligible);
        Assert.IsTrue(first.HasMore);
        var next = await fixture.Queries.CleanupAsync(policy, new() { PageSize = 1, IncludeSeriesParents = true, Cursor = first.NextCursor });
        Assert.AreEqual(1, next.Items.Length);
        Assert.AreEqual(MediaKind.Series, next.Items[0].Metrics.Item.Kind);
        Assert.AreNotEqual(first.Items[0].Metrics.Item.Key, next.Items[0].Metrics.Item.Key);
        Assert.IsFalse(next.HasMore);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Queries.CleanupAsync(policy,
            new() { PageSize = 1, Cursor = first.NextCursor }));
        Assert.AreEqual(3, (await fixture.Queries.CleanupAsync(policy, new() { ShowBlocked = true })).Items.Length);
        Assert.IsFalse(policy.IncludeNeverPlayed);
    }
}
