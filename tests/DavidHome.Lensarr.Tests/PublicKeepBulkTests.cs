using System.Diagnostics;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class PublicKeepBulkTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task TwentyFiveOfHundredExactPositionsAreAtomicDeduplicatedAndNeverResetExistingRequests()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, 100, secondRecipient: false);
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        var mail = Mail(fixture, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single());
        var before = ModelJson.Change((await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!).Json;
        var grants = (await fixture.Store.ReadAllAsync<PublicNoticeGrant>()).Select(grant => ModelJson.Change(grant).Json).ToArray();
        var selected = Enumerable.Range(0, 100).Where(position => position % 4 == 0).ToArray();
        var timer = Stopwatch.StartNew();
        var result = await fixture.PublicKeeps.CreateBulkAsync(mail.Token!, mail.KeepProof!, [.. selected, 0, 4], null, default);
        var elapsed = timer.Elapsed.TotalMilliseconds;
        Assert.AreEqual(25, result.RequestedCount);
        Assert.AreEqual(25, result.CreatedCount);
        Assert.AreEqual(0, result.UnchangedCount);
        CollectionAssert.AreEquivalent(selected, result.Items.Select(item => item.Position).ToArray());
        var keeps = await fixture.Store.ReadAllAsync<KeepRequest>();
        var frozen = await fixture.Store.ReadAllAsync<PublicNoticeItem>();
        var expectedKeys = frozen.Where(item => selected.Contains(item.Position)).Select(item => item.Item.ItemKey).ToArray();
        CollectionAssert.AreEquivalent(expectedKeys, keeps.Select(keep => keep.ItemKey).ToArray());
        Assert.IsTrue(keeps.All(keep => keep.Status == "pending" && keep.Reason == "" && keep.TargetFingerprint?.Length == 64));
        var repeated = await fixture.PublicKeeps.CreateBulkAsync(mail.Token!, mail.KeepProof!, selected, "Different reason must not overwrite", default);
        Assert.AreEqual(0, repeated.CreatedCount);
        Assert.AreEqual(25, repeated.UnchangedCount);
        Assert.IsTrue(repeated.Items.All(item => item.AlreadySubmitted));
        Assert.IsTrue((await fixture.Store.ReadAllAsync<KeepRequest>()).All(keep => keep.Reason == ""));
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "keep-request.bulk-created"));
        Assert.AreEqual(before, ModelJson.Change((await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!).Json);
        CollectionAssert.AreEqual(grants, (await fixture.Store.ReadAllAsync<PublicNoticeGrant>()).Select(grant => ModelJson.Change(grant).Json).ToArray());
        var unselected = frozen.First(item => !selected.Contains(item.Position)).Item.ItemKey;
        var candidates = await fixture.Cleanup.PreviewSelectionsAsync(batch.Policy, [expectedKeys[0], unselected], default);
        Assert.IsTrue(candidates.Single(candidate => candidate.Metrics.Item.Key == expectedKeys[0]).Reasons.Contains("Pending keep request"));
        Assert.IsFalse(candidates.Single(candidate => candidate.Metrics.Item.Key == unselected).Reasons.Contains("Pending keep request"));
        Assert.AreEqual(0, fixture.Sender.Calls);
        TestContext.WriteLine("Atomic 25-of-100 request milliseconds: " + elapsed);
    }

    [DataTestMethod]
    [DataRow("missing")]
    [DataRow("source")]
    [DataRow("library")]
    [DataRow("cancel")]
    [DataRow("privacy")]
    [DataRow("wrongProof")]
    public async Task OneInvalidSelectedItemOrAuthorityRejectsTheWholeSubsetWithoutPartialRequests(string change)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, 3, secondRecipient: false);
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        var mail = Mail(fixture, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single());
        var positions = new[] { 0, 1 };
        if (change == "missing")
        {
            positions = [0, 99];
        }
        else if (change is "source" or "library")
        {
            var item = (await fixture.Store.ReadAllAsync<PublicNoticeItem>()).Single(item => item.Position == 1);
            var source = (await fixture.Store.ReadAsync<SourceItem>(item.Target.SourceItemIds.Single()))!;
            await fixture.Store.WriteAsync(change == "source" ? source with { Files = [new("/different/physical-file.mkv", 1000)] } : source with { LibraryId = "private" });
        }
        else if (change == "cancel")
        {
            await fixture.Workflow.CancelAsync(batch.Id, "admin", default);
        }
        else if (change == "privacy")
        {
            var person = (await fixture.Store.ReadAsync<Person>("first"))!;
            await fixture.Store.WriteAsync(person with { ReportEnabled = false });
        }
        var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.PublicKeeps.CreateBulkAsync(mail.Token!,
            change == "wrongProof" ? new string('X', 43) : mail.KeepProof!, positions, "Please retain", default));
        Assert.AreEqual(404, error.StatusCode);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<KeepRequest>()).Length);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "keep-request.bulk-created"));
    }

    [TestMethod]
    public async Task AuditFailureRollsBackAllRequestsAndIndependentDuplicateSubmissionsCreateOnlyOneSet()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, 25, secondRecipient: false);
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        var mail = Mail(fixture, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single());
        var selected = Enumerable.Range(0, 25).ToArray();
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "CREATE TRIGGER fail_bulk_audit BEFORE INSERT ON documents WHEN NEW.type='AuditEntry' AND json_extract(NEW.json,'$.action')='keep-request.bulk-created' BEGIN SELECT RAISE(ABORT,'Synthetic audit rollback'); END";
        await command.ExecuteNonQueryAsync();
        await Assert.ThrowsExceptionAsync<SqliteException>(() => fixture.PublicKeeps.CreateBulkAsync(mail.Token!, mail.KeepProof!, selected, "Please retain", default));
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<KeepRequest>()).Length);
        command.CommandText = "DROP TRIGGER fail_bulk_audit";
        await command.ExecuteNonQueryAsync();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = Task.Run(async () =>
        {
            await start.Task;
            return await new SqliteKeepRequestStore(fixture.DatabasePath, fixture.Clock).SubmitAsync(NoticeTokens.Hash(mail.Token!)!, mail.KeepProof!, selected, "First reason", true, default);
        });
        var second = Task.Run(async () =>
        {
            await start.Task;
            return await new SqliteKeepRequestStore(fixture.DatabasePath, fixture.Clock).SubmitAsync(NoticeTokens.Hash(mail.Token!)!, mail.KeepProof!, selected, "Second reason", true, default);
        });
        start.SetResult();
        var results = await Task.WhenAll(first, second);
        Assert.AreEqual(25, results.Sum(result => result.CreatedCount));
        Assert.AreEqual(25, results.Sum(result => result.UnchangedCount));
        var keeps = await fixture.Store.ReadAllAsync<KeepRequest>();
        Assert.AreEqual(25, keeps.Length);
        Assert.AreEqual(1, keeps.Select(keep => keep.Reason).Distinct().Count());
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "keep-request.bulk-created"));
    }

    private static NoticeMailContent Mail(TestFixture fixture, ReportDelivery delivery) => fixture.NoticeProtection.ReadMail(delivery.NoticeContentCiphertext);
}
