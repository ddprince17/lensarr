using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class KeepBulkDecisionStoreTests
{
    [DataTestMethod]
    [DataRow("accepted")]
    [DataRow("declined")]
    public async Task TwentyFiveOfHundredAreAtomicAndReplayCannotDuplicateEffects(string answer)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await SeedAsync(fixture, 100);
        var keeps = await fixture.Store.ReadAllAsync<KeepRequest>();
        var selected = keeps.Take(25).Select(keep => Selection(keep, batch)).ToArray();
        var manual = new Protection { Id = "manual", ItemKey = keeps[0].ItemKey, Name = "Independent rule" };
        await fixture.Store.WriteAsync(manual);
        var planBefore = ModelJson.Change((await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!).Json;
        var result = await fixture.KeepDecisions.DecideBulkAsync([.. selected, selected[0]], answer, "administrator", default);
        Assert.AreEqual(25, result.Selected);
        Assert.AreEqual(25, result.Changed);
        Assert.AreEqual(0, result.Unchanged);
        Assert.IsTrue(result.Items.All(row => row.Status == answer && row.DecisionVersion == 1));
        Assert.AreEqual(75, (await fixture.Store.ReadAllAsync<KeepRequest>()).Count(keep => keep.Status == "pending"));
        Assert.AreEqual(answer == "accepted" ? 26 : 1, (await fixture.Store.ReadAllAsync<Protection>()).Length);
        Assert.AreEqual(25, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "keep-request." + answer));
        var replay = await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.KeepDecisions.DecideBulkAsync(selected, answer, "administrator", default));
        Assert.AreEqual(409, replay.StatusCode);
        Assert.AreEqual(25, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "keep-request." + answer));
        Assert.AreEqual(ModelJson.Change(manual).Json, ModelJson.Change((await fixture.Store.ReadAsync<Protection>(manual.Id))!).Json);
        Assert.AreEqual(planBefore, ModelJson.Change((await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!).Json);
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

    [DataTestMethod]
    [DataRow("version")]
    [DataRow("revision")]
    [DataRow("cancel")]
    [DataRow("source")]
    [DataRow("terminal")]
    public async Task OneIneligibleRowPreventsEverySelectedWrite(string change)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await SeedAsync(fixture, 25);
        var keeps = await fixture.Store.ReadAllAsync<KeepRequest>();
        var selected = keeps.Select(keep => Selection(keep, batch)).ToArray();
        Task<KeepBulkDecisionResult> decision;
        using (await fixture.Gate.EnterAccountChangeAsync())
        {
            decision = fixture.KeepDecisions.DecideBulkAsync(selected, "accepted", "administrator", default);
            Assert.IsFalse(decision.IsCompleted);
            if (change == "version")
            {
                await fixture.Store.WriteAsync(keeps[^1] with { DecisionVersion = 1 });
            }
            else if (change == "revision")
            {
                await fixture.Store.WriteAsync(batch with { Revision = batch.Revision + 1 });
            }
            else if (change == "cancel")
            {
                await fixture.Workflow.CancelAsync(batch.Id, "administrator", default);
            }
            else if (change == "terminal")
            {
                await fixture.Store.WriteAsync(keeps[^1] with { Status = "declined" });
            }
            else
            {
                var source = (await fixture.Store.ReadAsync<SourceItem>(batch.Targets[^1].SourceItemIds[0]))!;
                await fixture.Store.WriteAsync(source with { Available = false });
            }
        }
        Assert.AreEqual(409, (await Assert.ThrowsExceptionAsync<ReportingException>(() => decision)).StatusCode);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<Protection>()).Length);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "keep-request.accepted"));
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<KeepRequest>()).Count(keep => keep.Status == "accepted"));
    }

    [TestMethod]
    public async Task FailedLaterAuditRollsBackEarlierRowsAndProtections()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await SeedAsync(fixture, 25);
        var keeps = await fixture.Store.ReadAllAsync<KeepRequest>();
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "CREATE TRIGGER fail_bulk_audit BEFORE INSERT ON documents WHEN NEW.type='AuditEntry' AND json_extract(NEW.json,'$.action')='keep-request.accepted' AND (SELECT count(*) FROM documents WHERE type='KeepRequest' AND json_extract(json,'$.status')='accepted')=20 BEGIN SELECT RAISE(ABORT,'Synthetic bulk rollback'); END";
        await command.ExecuteNonQueryAsync();
        await Assert.ThrowsExceptionAsync<SqliteException>(() => fixture.KeepDecisions.DecideBulkAsync(keeps.Select(keep => Selection(keep, batch)).ToArray(), "accepted", "administrator", default));
        Assert.AreEqual(25, (await fixture.Store.ReadAllAsync<KeepRequest>()).Count(keep => keep.Status == "pending" && keep.DecisionVersion == 0));
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<Protection>()).Length);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "keep-request.accepted"));
    }

    [DataTestMethod]
    [DataRow("current")]
    [DataRow("cancelled")]
    [DataRow("revision")]
    public async Task MixedPlansShareOneAtomicSelection(string state)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var first = await SeedAsync(fixture, 2);
        var keeps = await fixture.Store.ReadAllAsync<KeepRequest>();
        var second = first with { Id = "second-plan" };
        await fixture.Store.WriteAsync(second);
        keeps[1] = keeps[1] with { BatchId = second.Id };
        await fixture.Store.WriteAsync(keeps[1]);
        var selected = new[] { Selection(keeps[0], first), Selection(keeps[1], second) };
        if (state == "cancelled")
        {
            await fixture.Workflow.CancelAsync(second.Id, "administrator", default);
        }
        else if (state == "revision")
        {
            await fixture.Store.WriteAsync(second with { Revision = second.Revision + 1 });
        }
        if (state == "current")
        {
            var result = await fixture.KeepDecisions.DecideBulkAsync(selected, "accepted", "administrator", default);
            Assert.AreEqual(2, result.Changed);
        }
        else
        {
            Assert.AreEqual(409, (await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.KeepDecisions.DecideBulkAsync(selected,
                "accepted", "administrator", default))).StatusCode);
        }
        Assert.AreEqual(state == "current" ? 2 : 0, (await fixture.Store.ReadAllAsync<Protection>()).Length);
        Assert.AreEqual(state == "current" ? 0 : 2, (await fixture.Store.ReadAllAsync<KeepRequest>()).Count(keep => keep.Status == "pending"));
    }

    [TestMethod]
    public async Task IndependentStoreWritersHaveOneWinnerAndCancelledWaitWritesNothing()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await SeedAsync(fixture, 2);
        var keeps = await fixture.Store.ReadAllAsync<KeepRequest>();
        var selected = keeps.Select(keep => Selection(keep, batch)).ToArray();
        using (await fixture.Gate.EnterAccountChangeAsync())
        {
            using var cancellation = new CancellationTokenSource();
            var waiting = fixture.KeepDecisions.DecideBulkAsync(selected, "accepted", "administrator", cancellation.Token);
            cancellation.Cancel();
            await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => waiting);
        }
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<Protection>()).Length);
        var resolved = keeps.ToDictionary(keep => keep.Id, keep => keep.BatchId);
        async Task<int> AttemptAsync(string answer)
        {
            try
            {
                await fixture.KeepRequests.DecideBulkAsync(selected, resolved, answer, "administrator", default);
                return 200;
            }
            catch (ReportingException exception) when (exception.StatusCode == 409)
            {
                return exception.StatusCode;
            }
        }
        var results = await Task.WhenAll(Task.Run(() => AttemptAsync("accepted")), Task.Run(() => AttemptAsync("declined")));
        CollectionAssert.AreEquivalent(new[] { 200, 409 }, results);
        var current = await fixture.Store.ReadAllAsync<KeepRequest>();
        Assert.IsTrue(current.All(keep => keep.DecisionVersion == 1));
        Assert.AreEqual(1, current.Select(keep => keep.Status).Distinct().Count());
        Assert.AreEqual(2, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action is "keep-request.accepted" or "keep-request.declined"));
    }

    private static KeepDecisionSelection Selection(KeepRequest keep, CleanupBatch batch) => new(keep.Id, keep.DecisionVersion, batch.Revision, keep.Status);

    private static async Task<CleanupBatch> SeedAsync(TestFixture fixture, int count)
    {
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, count, secondRecipient: false);
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        var mail = fixture.NoticeProtection.ReadMail((await fixture.Store.ReadAllAsync<ReportDelivery>()).Single().NoticeContentCiphertext);
        await fixture.PublicKeeps.CreateBulkAsync(mail.Token!, mail.KeepProof!, Enumerable.Range(0, count).ToArray(), "Please retain", default);
        return batch;
    }
}
