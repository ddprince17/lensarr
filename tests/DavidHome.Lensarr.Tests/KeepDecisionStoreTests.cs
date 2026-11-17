using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class KeepDecisionStoreTests
{
    [DataTestMethod]
    [DataRow("cancelled")]
    [DataRow("revision")]
    [DataRow("execution")]
    public async Task QueuedAnswerRereadsCanonicalPlanAfterItsLeaseWait(string change)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, 1, secondRecipient: false);
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        var mail = fixture.NoticeProtection.ReadMail((await fixture.Store.ReadAllAsync<ReportDelivery>()).Single().NoticeContentCiphertext);
        await fixture.PublicKeeps.CreateAsync(mail.Token!, mail.KeepProof!, 0, "Please retain", default);
        var keep = (await fixture.Store.ReadAllAsync<KeepRequest>()).Single();
        Task<KeepRequestRow> decision;
        using (await fixture.Gate.EnterAccountChangeAsync())
        {
            decision = fixture.KeepDecisions.DecideAsync(keep.Id, new("accepted", 0, batch.Revision, null, "administrator"), default);
            Assert.IsFalse(decision.IsCompleted);
            await fixture.Store.WriteAsync(change switch
            {
                "cancelled" => batch with { CancellationRequestedAt = fixture.Now },
                "revision" => batch with { Revision = batch.Revision + 1 },
                _ => batch with { ExecutionConfirmedAt = fixture.Now }
            });
        }
        var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => decision);
        Assert.AreEqual(409, error.StatusCode);
        Assert.AreEqual("pending", (await fixture.Store.ReadAsync<KeepRequest>(keep.Id))!.Status);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<Protection>()).Length);
    }

    [TestMethod]
    public async Task CompetingAnswerVersionsHaveOneWinnerAndCancelledWaitMakesNoChanges()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, 1, secondRecipient: false);
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        var mail = fixture.NoticeProtection.ReadMail((await fixture.Store.ReadAllAsync<ReportDelivery>()).Single().NoticeContentCiphertext);
        await fixture.PublicKeeps.CreateAsync(mail.Token!, mail.KeepProof!, 0, "Please retain", default);
        var keep = (await fixture.Store.ReadAllAsync<KeepRequest>()).Single();
        using (await fixture.Gate.EnterAccountChangeAsync())
        {
            using var cancellation = new CancellationTokenSource();
            var queued = fixture.KeepDecisions.DecideAsync(keep.Id, new("accepted", 0, batch.Revision, null, "administrator"), cancellation.Token);
            cancellation.Cancel();
            await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => queued);
        }
        var first = fixture.KeepDecisions.DecideAsync(keep.Id, new("accepted", 0, batch.Revision, null, "administrator"), default);
        var second = fixture.KeepDecisions.DecideAsync(keep.Id, new("declined", 0, batch.Revision, null, "other-administrator"), default);
        var winner = await first;
        Assert.AreEqual("accepted", winner.Status);
        var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => second);
        Assert.AreEqual(409, error.StatusCode);
        Assert.AreEqual(1, (await fixture.Store.ReadAsync<KeepRequest>(keep.Id))!.DecisionVersion);
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<Protection>()).Length);
    }

    [DataTestMethod]
    [DataRow("accepted")]
    [DataRow("declined")]
    public async Task FirstPendingReadyAnswerResolvesOnlyItsRequestWithoutChangingDeadlineOrAuthorizingExecution(string answer)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, 2, secondRecipient: false);
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        var mail = fixture.NoticeProtection.ReadMail((await fixture.Store.ReadAllAsync<ReportDelivery>()).Single().NoticeContentCiphertext);
        await fixture.PublicKeeps.CreateBulkAsync(mail.Token!, mail.KeepProof!, [0, 1], "Please retain", default);
        var requests = await fixture.Store.ReadAllAsync<KeepRequest>();
        var completed = fixture.Now.AddDays(-batch.NoticeDays - 1);
        var ready = batch with { Status = BatchStatus.Ready, NoticesCompletedAt = completed, DeleteAfter = completed.AddDays(batch.NoticeDays), ReadyAt = fixture.Now };
        await fixture.Store.WriteAsync(ready);
        var before = ModelJson.Change(ready).Json;
        var result = await fixture.KeepDecisions.DecideAsync(requests[0].Id, new(answer, 0, batch.Revision, null, "administrator"), default);
        Assert.AreEqual(answer, result.Status);
        Assert.AreEqual(1, result.DecisionVersion);
        Assert.IsFalse(result.CanChangeDecision);
        Assert.AreEqual("waitingExpired", result.DecisionBlocker);
        Assert.AreEqual(before, ModelJson.Change((await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!).Json);
        Assert.AreEqual("pending", (await fixture.Store.ReadAsync<KeepRequest>(requests[1].Id))!.Status);
        var candidates = await fixture.Cleanup.PreviewSelectionsAsync(batch.Policy, [requests[1].ItemKey], default);
        Assert.IsTrue(candidates.Single().Reasons.Contains("Pending keep request"));
        Assert.AreEqual(answer == "accepted" ? 1 : 0, (await fixture.Store.ReadAllAsync<Protection>()).Count(rule => rule.KeepRequestId == requests[0].Id));
        var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.KeepDecisions.DecideAsync(requests[0].Id,
            new(answer == "accepted" ? "declined" : "accepted", 1, batch.Revision, "Changed my answer", "administrator"), default));
        Assert.AreEqual(409, error.StatusCode);
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

    [TestMethod]
    public async Task VersionedCorrectionRemovesOnlyExactOwnedRuleAndOtherPairedItemsRemainRequestable()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, 3, secondRecipient: false);
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        var mail = fixture.NoticeProtection.ReadMail((await fixture.Store.ReadAllAsync<ReportDelivery>()).Single().NoticeContentCiphertext);
        await fixture.PublicKeeps.CreateAsync(mail.Token!, mail.KeepProof!, 0, "Please retain", default);
        var keep = (await fixture.Store.ReadAllAsync<KeepRequest>()).Single();
        var manual = new Protection { Id = "manual", ItemKey = keep.ItemKey, Name = "Independent manual rule", CreatedBy = "administrator" };
        await fixture.Store.WriteAsync(manual);
        var before = ModelJson.Change((await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!).Json;
        var accepted = await fixture.KeepDecisions.DecideAsync(keep.Id, new("accepted", 0, batch.Revision, null, "administrator"), default);
        Assert.AreEqual(1, accepted.DecisionVersion);
        var owned = (await fixture.Store.ReadAllAsync<Protection>()).Single(rule => rule.KeepRequestId == keep.Id);
        await fixture.PublicKeeps.CreateAsync(mail.Token!, mail.KeepProof!, 1, "Another item remains requestable", default);
        var conflict = await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.KeepDecisions.DecideAsync(keep.Id,
            new("declined", 0, batch.Revision, "Stale answer", "administrator"), default));
        Assert.AreEqual(409, conflict.StatusCode);
        var declined = await fixture.KeepDecisions.DecideAsync(keep.Id, new("declined", 1, batch.Revision, "Keep the independent manual protection", "administrator"), default);
        Assert.AreEqual(2, declined.DecisionVersion);
        Assert.AreEqual("declined", declined.Status);
        Assert.IsNull(await fixture.Store.ReadAsync<Protection>(owned.Id));
        Assert.AreEqual(ModelJson.Change(manual).Json, ModelJson.Change((await fixture.Store.ReadAsync<Protection>(manual.Id))!).Json);
        await fixture.PublicKeeps.CreateAsync(mail.Token!, mail.KeepProof!, 2, "Third item remains requestable", default);
        var replay = await fixture.PublicKeeps.CreateAsync(mail.Token!, mail.KeepProof!, 0, "Must not reopen", default);
        Assert.AreEqual("declined", replay.Status);
        Assert.AreEqual(before, ModelJson.Change((await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!).Json);
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "keep-request.decision-changed"));
        var rows = await fixture.KeepRequests.ListAsync(new() { Search = "first" }, null, true, default);
        Assert.AreEqual(3, rows.Items.Length);
        Assert.IsTrue(rows.Items.All(row => row.PersonName == "first" && row.ItemTitle.StartsWith("Feature", StringComparison.Ordinal)));
    }

    [DataTestMethod]
    [DataRow("legacy")]
    [DataRow("edited")]
    [DataRow("cancelled")]
    [DataRow("revision")]
    [DataRow("source")]
    public async Task UnsafeCorrectionsConflictWithoutRemovingProtectionOrChangingAnswer(string change)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, 1, secondRecipient: false);
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        var mail = fixture.NoticeProtection.ReadMail((await fixture.Store.ReadAllAsync<ReportDelivery>()).Single().NoticeContentCiphertext);
        await fixture.PublicKeeps.CreateAsync(mail.Token!, mail.KeepProof!, 0, "Please retain", default);
        var keep = (await fixture.Store.ReadAllAsync<KeepRequest>()).Single();
        await fixture.KeepDecisions.DecideAsync(keep.Id, new("accepted", 0, batch.Revision, null, "administrator"), default);
        keep = (await fixture.Store.ReadAsync<KeepRequest>(keep.Id))!;
        var rule = (await fixture.Store.ReadAllAsync<Protection>()).Single();
        if (change == "legacy")
        {
            await fixture.Store.WriteAsync(keep with { DecisionProtectionId = null, DecisionProtectionFingerprint = null });
        }
        else if (change == "edited")
        {
            await fixture.Store.WriteAsync(rule with { Name = "Independently edited" });
        }
        else if (change == "cancelled")
        {
            await fixture.Workflow.CancelAsync(batch.Id, "administrator", default);
        }
        else if (change == "revision")
        {
            await fixture.Store.WriteAsync(batch with { Revision = batch.Revision + 1 });
        }
        else
        {
            var target = batch.Targets.Single();
            var source = (await fixture.Store.ReadAsync<SourceItem>(target.SourceItemIds.Single()))!;
            await fixture.Store.WriteAsync(source with { Available = false });
        }
        var before = ModelJson.Change((await fixture.Store.ReadAsync<KeepRequest>(keep.Id))!).Json;
        var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.KeepDecisions.DecideAsync(keep.Id,
            new("declined", 1, batch.Revision, "Explicit corrected answer", "administrator"), default));
        Assert.AreEqual(409, error.StatusCode);
        Assert.AreEqual(before, ModelJson.Change((await fixture.Store.ReadAsync<KeepRequest>(keep.Id))!).Json);
        Assert.IsNotNull(await fixture.Store.ReadAsync<Protection>(rule.Id));
    }

    [TestMethod]
    public async Task FailedAuditRollsBackAnswerAndOwnedProtectionTogether()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, 1, secondRecipient: false);
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        var mail = fixture.NoticeProtection.ReadMail((await fixture.Store.ReadAllAsync<ReportDelivery>()).Single().NoticeContentCiphertext);
        await fixture.PublicKeeps.CreateAsync(mail.Token!, mail.KeepProof!, 0, "Please retain", default);
        var keep = (await fixture.Store.ReadAllAsync<KeepRequest>()).Single();
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "CREATE TRIGGER fail_decision_audit BEFORE INSERT ON documents WHEN NEW.type='AuditEntry' AND json_extract(NEW.json,'$.action')='keep-request.accepted' BEGIN SELECT RAISE(ABORT,'Synthetic audit rollback'); END";
        await command.ExecuteNonQueryAsync();
        await Assert.ThrowsExceptionAsync<SqliteException>(() => fixture.KeepDecisions.DecideAsync(keep.Id, new("accepted", 0, batch.Revision, null, "administrator"), default));
        Assert.AreEqual(ModelJson.Change(keep).Json, ModelJson.Change((await fixture.Store.ReadAsync<KeepRequest>(keep.Id))!).Json);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<Protection>()).Length);
    }
}
