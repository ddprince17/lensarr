using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class CleanupPolicyRulesTests
{
    [TestMethod]
    public void MissingSizeAndDateRemainUnknownWhileKnownFailuresTakePrecedence()
    {
        var now = DateTimeOffset.UtcNow;
        var policy = new CleanupPolicy { IncludeNeverPlayed = true, MinimumSizeBytes = 100 };
        var facts = new CleanupPolicyFacts(MediaKind.Series, now.AddYears(-3), null, 1, null, false, null);
        var missing = CleanupPolicyRules.Failures(facts, policy, now);
        Assert.IsNull(CleanupPolicyRules.Eligible(missing));
        Assert.IsTrue(missing.HasFlag(CleanupPolicyFailure.SizeUnknown));
        Assert.IsTrue(missing.HasFlag(CleanupPolicyFailure.PlaybackDateUnknown));
        Assert.AreEqual(false, CleanupPolicyRules.Eligible(CleanupPolicyRules.Failures(facts with { LastPlayedAt = now }, policy, now)));
        Assert.AreEqual(false, CleanupPolicyRules.Eligible(CleanupPolicyRules.Failures(facts with { EstimatedBytes = 50 }, policy, now)));
        Assert.AreEqual(true, CleanupPolicyRules.Eligible(CleanupPolicyRules.Failures(facts with { LastPlayedAt = now.AddYears(-2), EstimatedBytes = 1000 }, policy, now)));
    }

    [TestMethod]
    public void InventoryProofAndScopeLimitsAreNotPolicyCriteria()
    {
        var now = DateTimeOffset.UtcNow;
        var metric = new TitleMetrics
        {
            Item = new() { Key = "series", Kind = MediaKind.Series, LatestAddedAt = now.AddYears(-3), EstimatedBytes = null, ScopeReasons = ["Unverified inventory", "Over 200 episodes"] }
        };
        var decision = CleanupPolicyRules.Evaluate(metric, new() { IncludeNeverPlayed = true }, now);
        Assert.AreEqual(true, decision.PolicyEligible);
        Assert.AreEqual(0, decision.OwnReasons.Length);
        var candidate = new CleanupCandidate(metric, true, []) { Eligibility = decision };
        Assert.IsTrue(CleanupAncestorPolicies.Apply(candidate, [decision with { PolicyEligible = null }]).Eligible);
        Assert.IsFalse(CleanupAncestorPolicies.Apply(candidate, [decision with { PolicyEligible = false }]).Eligible);
    }
}
