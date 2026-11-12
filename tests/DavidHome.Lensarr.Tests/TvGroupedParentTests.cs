using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class TvGroupedParentTests
{
    [TestMethod]
    public async Task ParentDiscoveryCannotRetainKnownPolicyFailuresButKeepsUncertifiedPolicyPass()
    {
        await using var fixture = new TestFixture();
        await TvBrowseFixture.SeedAsync(fixture, 2, 30, unknown: false);
        await fixture.SeedAsync(fixture.Movie("plex", "movie", "different-movie") with { Files = [new("/movies/separate/movie.mkv", 1000)] });
        var policy = new CleanupPolicy();
        var hidden = await fixture.Queries.CleanupAsync(policy, new() { PageSize = 1 });
        Assert.AreEqual(0, hidden.Items.Length);
        var parents = await fixture.Queries.CleanupAsync(policy, new() { PageSize = 1, IncludeSeriesParents = true });
        Assert.AreEqual(0, parents.Items.Length, "Known policy-false parents are hidden even with parent discovery enabled.");
        var shown = await fixture.Queries.CleanupAsync(policy, new() { ShowBlocked = true, IncludeSeriesParents = true });
        Assert.AreEqual(3, shown.Items.Length);
        Assert.IsTrue(shown.Items.All(candidate => !candidate.Eligible && candidate.Eligibility.PolicyEligible == false));
        var unknownInventoryPolicy = policy with { IncludeNeverPlayed = true };
        var discoverable = await fixture.Queries.CleanupAsync(unknownInventoryPolicy, new() { PageSize = 1, IncludeSeriesParents = true });
        Assert.AreEqual(1, discoverable.Items.Length, "An unavailable whole-scope operation does not imply policy failure.");
        Assert.IsFalse(policy.IncludeNeverPlayed);
    }
}
