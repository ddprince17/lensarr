using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class CleanupReviewFreshnessTests
{
    [TestMethod]
    public void PermissionAlternativesUseTheirLongestGrantWhileRequiredItemsUseTheEarliestBoundary()
    {
        var now = DateTimeOffset.UtcNow;
        var person = new Person
        {
            LibraryAccessConfirmed = true,
            LibraryGrants = [new("a", now.AddMinutes(1)), new("b", now.AddMinutes(5)), new("c", now.AddMinutes(3))]
        };
        Assert.AreEqual(now.AddMinutes(3), CleanupReviewFreshness.PermissionUntil(person, [["a", "b"], ["c"]], now));
        Assert.AreEqual(now.AddMinutes(1), CleanupReviewFreshness.PermissionUntil(person, [], now));
        Assert.AreEqual(now, CleanupReviewFreshness.PermissionUntil(person, [["missing"]], now));
        person.LibraryGrants = [new("a", null)];
        Assert.AreEqual(DateTimeOffset.MaxValue, CleanupReviewFreshness.PermissionUntil(person, [["a"]], now));
    }

    [TestMethod]
    public void PolicyBoundaryUsesTheSameScopedFactsAndIgnoresAlreadyPassedTransitions()
    {
        var now = DateTimeOffset.UtcNow;
        var policy = new CleanupPolicy { MinimumAgeDays = 90, InactiveDays = 365, NeverPlayedAgeDays = 180 };
        var facts = new CleanupPolicyFacts(MediaKind.Movie, now.AddDays(-90).AddSeconds(30), now.AddDays(-365).AddSeconds(10), 1, null, false, 1000);
        Assert.AreEqual(now.AddSeconds(10), CleanupReviewFreshness.PolicyUntil(facts, policy, now));
        facts = facts with { LastPlayedAt = null, RecordedPlays = 0, AddedAt = now.AddDays(-180).AddSeconds(20) };
        Assert.AreEqual(now.AddSeconds(20), CleanupReviewFreshness.PolicyUntil(facts, policy, now));
        Assert.AreEqual(DateTimeOffset.MaxValue, CleanupReviewFreshness.PolicyUntil(facts with { AddedAt = now.AddDays(-400) }, policy, now));
    }
}
