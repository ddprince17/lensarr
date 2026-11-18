using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class NoticeRecipientDispositionTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 18, 1, 0, 0, TimeSpan.Zero);

    [DataTestMethod]
    [DataRow(false, false, "eligible", false)]
    [DataRow(true, false, "excludable", false)]
    [DataRow(false, true, "heldReview", true)]
    [DataRow(true, true, "heldReview", true)]
    public void ContactAndReviewFlagsRemainIndependent(bool missingEmail, bool changedAccess, string disposition, bool requiresReview)
    {
        var person = Person(missingEmail, changedAccess);
        var status = NoticeRecipientDisposition.Classify(Batch(), person.Id, person, false, false, null, [["jellyfin:movies"]], Now);
        Assert.AreEqual(disposition, status.Disposition);
        Assert.AreEqual(missingEmail, status.MissingEmail);
        Assert.AreEqual(requiresReview, status.RequiresReview);
        Assert.AreEqual(changedAccess && !missingEmail, status.CanApprove);
        Assert.AreEqual(changedAccess, status.CanExclude);
    }

    [TestMethod]
    public void StaleScopeCannotBeReviewedIntoAccessButAnIndependentFreshScopeRemainsUsable()
    {
        var person = Person(false, true) with
        {
            LibraryGrants = [new("plex:movies", Now.AddSeconds(-1)), new("jellyfin:movies", Now.AddHours(1))]
        };
        var safe = NoticeRecipientDisposition.Classify(Batch(), person.Id, person, false, false, null, [["plex:movies", "jellyfin:movies"]], Now);
        Assert.AreEqual("heldReview", safe.Disposition);
        Assert.IsTrue(safe.CanApprove);
        var stale = NoticeRecipientDisposition.Classify(Batch(), person.Id, person, false, false, null, [["plex:movies"]], Now);
        Assert.AreEqual("heldBlocked", stale.Disposition);
        Assert.IsFalse(stale.CanApprove);
        Assert.AreEqual("accessStale", stale.Reason);
    }

    [TestMethod]
    public void MissingOrMergedIdentityNeverBecomesAnEligibleFabricatedReport()
    {
        foreach (var person in new Person?[] { null, Person(false, false) with { MergedIntoId = "different-person" } })
        {
            var status = NoticeRecipientDisposition.Classify(Batch(), "recipient", person, false, false, null, [["jellyfin:movies"]], Now);
            Assert.AreEqual("heldBlocked", status.Disposition);
            Assert.AreEqual("identityChanged", status.Reason);
            Assert.IsFalse(status.CanApprove);
            Assert.IsNull(status.Report);
        }
    }

    [TestMethod]
    public void ExistingCapabilityOrAttemptHistoryPreventsBothRecipientResolutionCommands()
    {
        var person = Person(false, true);
        var status = NoticeRecipientDisposition.Classify(Batch(), person.Id, person, false, true, null, [["jellyfin:movies"]], Now);
        Assert.IsFalse(status.CanApprove);
        Assert.IsFalse(status.CanExclude);
        Assert.IsTrue(status.HasDeliveryHistory);
    }

    private static Person Person(bool missing, bool changed) => new()
    {
        Id = "recipient",
        Name = "Synthetic person",
        Email = missing ? null : "Person@Example.test",
        ReportEnabled = true,
        LibraryAccessConfirmed = true,
        AllowedLibraryIds = ["jellyfin:movies"],
        LibraryAccessInvalidatedAt = changed ? Now.AddMinutes(-1) : Now.AddDays(-2)
    };

    private static CleanupBatch Batch() => new()
    {
        Id = "plan",
        Status = BatchStatus.Notices,
        NoticesStartedAt = Now.AddHours(-1),
        NoticeRecipientIds = ["recipient"]
    };
}
