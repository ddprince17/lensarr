using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class KeepDecisionRulesTests
{
    [TestMethod]
    public void ExpiredReadyPendingCanBeResolvedButATerminalAnswerCannotBeChanged()
    {
        var now = DateTimeOffset.UtcNow;
        var batch = Batch(now) with { Status = BatchStatus.Ready, NoticesCompletedAt = now.AddDays(-3), DeleteAfter = now.AddDays(-1) };
        var keep = new KeepRequest { Id = "keep", BatchId = batch.Id, ItemKey = "feature", Status = "pending" };
        Assert.IsNull(KeepDecisionRules.Blocker(keep, batch, null, now));
        Assert.IsTrue(KeepDecisionRules.Row(keep, batch, null, null, now, true).CanDecide);
        var terminal = keep with { Status = "declined", DecisionVersion = 1, DecisionPlanRevision = batch.Revision };
        Assert.AreEqual("waitingExpired", KeepDecisionRules.Blocker(terminal, batch, null, now));
        Assert.IsFalse(KeepDecisionRules.Row(terminal, batch, null, null, now, true).CanChangeDecision);
    }

    [TestMethod]
    public void LegacyAndIndependentlyEditedProtectionsCannotBeAutomaticallyUndone()
    {
        var now = DateTimeOffset.UtcNow;
        var batch = Batch(now);
        var keep = new KeepRequest { Id = "keep", BatchId = batch.Id, ItemKey = "feature", Status = "accepted" };
        Assert.AreEqual("legacyProtectionOwnership", KeepDecisionRules.Blocker(keep, batch, null, now));
        var owned = new Protection { Id = "owned", ItemKey = "feature", KeepRequestId = keep.Id, Name = "Accepted request", CreatedBy = "admin" };
        keep = keep with { DecisionProtectionId = owned.Id, DecisionProtectionFingerprint = KeepDecisionRules.ProtectionFingerprint(owned), DecisionVersion = 1, DecisionPlanRevision = batch.Revision };
        Assert.IsNull(KeepDecisionRules.Blocker(keep, batch, owned, now));
        Assert.AreEqual("protectionChanged", KeepDecisionRules.Blocker(keep, batch, owned with { ItemKeys = ["another-feature"] }, now));
        Assert.AreEqual("protectionChanged", KeepDecisionRules.Blocker(keep, batch, owned with { KeepRequestId = null }, now));
        var row = KeepDecisionRules.Row(keep, batch, null, owned with { Name = "Manually edited" }, now, true);
        Assert.IsFalse(row.CanChangeDecision);
        Assert.AreEqual("#exceptions", row.ProtectionReviewUrl);
    }

    [DataTestMethod]
    [DataRow(BatchStatus.Queued)]
    [DataRow(BatchStatus.Executing)]
    [DataRow(BatchStatus.Completed)]
    [DataRow(BatchStatus.Cancelled)]
    public void IrreversibleAndCancelledPlansDoNotAcceptEvenAFirstPendingDecision(BatchStatus phase)
    {
        var now = DateTimeOffset.UtcNow;
        var batch = Batch(now) with { Status = phase };
        var keep = new KeepRequest { Id = "keep", ItemKey = "feature" };
        Assert.IsNotNull(KeepDecisionRules.Blocker(keep, batch, null, now));
    }

    [DataTestMethod]
    [DataRow("accepted")]
    [DataRow("declined")]
    public void TerminalAnswersRespectOriginalDeadlineAndCurrentDecisionRevision(string status)
    {
        var now = DateTimeOffset.UtcNow;
        var batch = Batch(now) with { Status = BatchStatus.Waiting, NoticesCompletedAt = now.AddDays(-1), DeleteAfter = now.AddDays(1) };
        var owned = new Protection { Id = "owned", KeepRequestId = "keep", ItemKey = "feature" };
        var keep = new KeepRequest
        {
            Id = "keep",
            ItemKey = "feature",
            Status = status,
            DecisionVersion = 1,
            DecisionPlanRevision = batch.Revision,
            DecisionProtectionId = owned.Id,
            DecisionProtectionFingerprint = KeepDecisionRules.ProtectionFingerprint(owned)
        };
        Assert.IsNull(KeepDecisionRules.Blocker(keep, batch, owned, now));
        Assert.AreEqual("planRevisionChanged", KeepDecisionRules.Blocker(keep with { DecisionPlanRevision = batch.Revision - 1 }, batch, owned, now));
        Assert.AreEqual("waitingExpired", KeepDecisionRules.Blocker(keep, batch with { NoticesCompletedAt = now.AddDays(-2), DeleteAfter = now }, owned, now));
    }

    private static CleanupBatch Batch(DateTimeOffset now) => new()
    {
        Id = "plan",
        Revision = 1,
        Status = BatchStatus.Notices,
        NoticesStartedAt = now.AddDays(-4),
        NoticeDays = 2,
        Targets = [new() { ItemKey = "feature", SourceItemIds = ["copy"], LibraryIds = ["plex:movies"], Fingerprint = "frozen", AssetKeys = ["asset"] }]
    };
}
