using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class PublicNoticeKeepTests
{
    [TestMethod]
    public async Task InvalidWriteProofCannotTriggerPhysicalInventoryReads()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, 1, secondRecipient: false);
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        var mail = fixture.NoticeProtection.ReadMail((await fixture.Store.ReadAllAsync<ReportDelivery>()).Single().NoticeContentCiphertext);
        var probe = new KeepQueryProbe(fixture.NoticeQueries);
        var service = new PublicNoticeKeepService(fixture.Store, probe, fixture.Gate, fixture.Coordinator, fixture.Clock, fixture.KeepRequests);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => service.CreateAsync(mail.Token!, new string('X', 43), 0, "Please retain", default));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => service.StateAsync(mail.Token!, new string('X', 43), 0, default));
        Assert.AreEqual(0, probe.InventoryReads);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<KeepRequest>()).Length);
    }

    [TestMethod]
    public async Task UnderLimitNoticeHasSeparateProofAndIdempotentPendingRequestWithAuditAndCleanupProtection()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 2, secondRecipient: false);
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        var delivery = (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single();
        var mail = fixture.NoticeProtection.ReadMail(delivery.NoticeContentCiphertext);
        Assert.IsNotNull(mail.Token);
        Assert.IsNotNull(mail.KeepProof);
        Assert.AreNotEqual(mail.Token, mail.KeepProof);
        StringAssert.Contains(mail.Text, "request to keep");
        var grant = (await fixture.Store.ReadAllAsync<PublicNoticeGrant>()).Single();
        Assert.AreEqual(NoticeTokens.KeepHash(grant, mail.KeepProof), grant.KeepProofHash);
        Assert.IsNull(await fixture.PublicKeeps.StateAsync(mail.Token, mail.KeepProof, 0, default));
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<KeepRequest>()).Length);
        var result = await fixture.PublicKeeps.CreateAsync(mail.Token, mail.KeepProof, 0, "Please retain this feature", default);
        Assert.AreEqual("pending", result.Status);
        Assert.IsFalse(result.AlreadySubmitted);
        var repeat = await fixture.PublicKeeps.CreateAsync(mail.Token, mail.KeepProof, 0, "Different repeat reason", default);
        Assert.IsTrue(repeat.AlreadySubmitted);
        var keep = (await fixture.Store.ReadAllAsync<KeepRequest>()).Single();
        Assert.AreEqual("Please retain this feature", keep.Reason);
        Assert.AreEqual("first", keep.PersonId);
        Assert.AreEqual(batch.Id, keep.BatchId);
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "keep-request.created"));
        var candidates = await fixture.Cleanup.PreviewSelectionsAsync(batch.Policy, [keep.ItemKey], default);
        Assert.IsFalse(candidates.Single().Eligible);
        Assert.IsTrue(candidates.Single().Reasons.Contains("Pending keep request"));
        var current = (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!;
        Assert.AreEqual(batch.Revision, current.Revision);
        Assert.AreEqual(batch.Status, current.Status);
        Assert.IsNull(current.DeleteAfter);
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

    [DataTestMethod]
    [DataRow("readOnly")]
    [DataRow("wrongProof")]
    [DataRow("otherRecipient")]
    [DataRow("position")]
    public async Task ReadOnlyAndUnboundProofsCannotWrite(string change)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1);
        var snapshot = await fixture.Catalog.ReadAsync();
        var first = snapshot.People.Single(person => person.Id == "first");
        var issue = fixture.PublicNotices.Issue(batch, first, ReportService.Build(batch, first, snapshot), change != "readOnly", "https://local.test");
        await fixture.Store.CommitAsync([ModelJson.Change(issue.Grant), .. issue.Items.Select(ModelJson.Change)]);
        var proof = issue.KeepProof ?? NoticeTokens.Create();
        if (change == "wrongProof")
        {
            proof = issue.Token;
        }
        if (change == "otherRecipient")
        {
            var other = fixture.PublicNotices.Issue(batch, snapshot.People.Single(person => person.Id == "second"), ReportService.Build(batch, snapshot.People.Single(person => person.Id == "second"), snapshot), true, "https://local.test");
            proof = other.KeepProof!;
        }
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.PublicKeeps.CreateAsync(issue.Token, proof, change == "position" ? 99 : 0, "Please keep", default));
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<KeepRequest>()).Length);
    }

    [TestMethod]
    public async Task MissingPublicUrlFailsAtomicallyEvenBelowTheEmailLimit()
    {
        await using var fixture = new TestFixture(applicationUrl: "");
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 2);
        var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Reports.QueueAsync(batch.Id, "admin", default));
        StringAssert.Contains(error.Message, "public application URL");
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<PublicNoticeGrant>()).Length);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Length);
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

    [DataTestMethod]
    [DataRow("accepted")]
    [DataRow("declined")]
    public async Task ExistingAdministratorDecisionIsNeverResetByReplay(string status)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1, secondRecipient: false);
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        var mail = fixture.NoticeProtection.ReadMail((await fixture.Store.ReadAllAsync<ReportDelivery>()).Single().NoticeContentCiphertext);
        await fixture.PublicKeeps.CreateAsync(mail.Token!, mail.KeepProof!, 0, "Please retain", default);
        var keep = (await fixture.Store.ReadAllAsync<KeepRequest>()).Single();
        await fixture.Store.WriteAsync(keep with { Status = status });
        var result = await fixture.PublicKeeps.CreateAsync(mail.Token!, mail.KeepProof!, 0, "Another reason", default);
        Assert.AreEqual(status, result.Status);
        Assert.AreEqual(status, (await fixture.Store.ReadAsync<KeepRequest>(keep.Id))!.Status);
    }
}
