using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class KeepBulkDecisionRulesTests
{
    [TestMethod]
    public void ExactDuplicatesAreStableButConflictingExpectationsAreRejected()
    {
        var item = new KeepDecisionSelection("a", 0, 2, "pending");
        CollectionAssert.AreEqual(new[] { item }, KeepBulkDecisionRules.Normalize("accepted", [item, item]));
        var error = Assert.ThrowsException<ReportingException>(() => KeepBulkDecisionRules.Normalize("accepted", [item, item with { ExpectedVersion = 1 }]));
        Assert.AreEqual(400, error.StatusCode);
    }

    [TestMethod]
    public void BoundsAndTerminalSelectionsFailClosed()
    {
        var item = new KeepDecisionSelection("a", 0, 2, "pending");
        foreach (var input in new[] { Array.Empty<KeepDecisionSelection>(), Enumerable.Repeat(item, 101).ToArray(), new[] { item with { ExpectedVersion = -1 } } })
        {
            Assert.AreEqual(400, Assert.ThrowsException<ReportingException>(() => KeepBulkDecisionRules.Normalize("accepted", input)).StatusCode);
        }
        Assert.AreEqual(400, Assert.ThrowsException<ReportingException>(() => KeepBulkDecisionRules.Normalize("other", [item])).StatusCode);
        var terminal = Assert.ThrowsException<ReportingException>(() => KeepBulkDecisionRules.Normalize("declined", [item with { ExpectedStatus = "accepted" }]));
        Assert.AreEqual(409, terminal.StatusCode);
        Assert.AreEqual("notPending", terminal.KeepDecision!.Reason);
        CollectionAssert.AreEqual(new[] { "a" }, terminal.KeepDecision.AffectedIds);
    }
}
