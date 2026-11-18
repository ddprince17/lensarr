using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class NoticePartialQueueTests
{
    [TestMethod]
    public async Task ChangedRecipientIsHeldWithoutMailOrCapabilityWhileStableRecipientQueues()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 2);
        var first = (await fixture.Store.ReadAsync<Person>("first"))!;
        await fixture.Store.WriteAsync(first with { LibraryAccessInvalidatedAt = batch.NoticesStartedAt!.Value.AddTicks(1) });

        var result = await fixture.Reports.QueueAsync(batch.Id, "admin", default);

        Assert.AreEqual(1, result.Queued);
        var rows = await fixture.Store.ReadAllAsync<ReportDelivery>();
        var held = rows.Single(row => row.PersonId == "first");
        Assert.AreEqual(DeliveryStatus.ReviewRequired, held.Status);
        Assert.AreEqual(0, held.SmtpAttemptCount);
        Assert.IsNull(held.SmtpAttemptedAt);
        Assert.IsNull(held.SmtpClaimId);
        Assert.IsNull(held.PublicNoticeGrantId);
        Assert.AreEqual("", held.NoticeContentCiphertext);
        Assert.IsNull(held.NextAttemptAt);
        Assert.IsFalse((await fixture.Store.ReadAllAsync<PublicNoticeGrant>()).Any(grant => grant.PersonId == "first"));
        Assert.IsFalse((await new SqliteNoticeOutbox(fixture.DatabasePath).DueAsync(DateTimeOffset.UtcNow.AddDays(1), 100, default)).Any(row => row.Id == held.Id));
        var ledgerBefore = (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "reports.queued");
        var heldBefore = (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "notice.recipient.held");
        Assert.AreEqual(1, heldBefore);
        var grantIds = (await fixture.Store.ReadAllAsync<PublicNoticeGrant>()).Select(grant => grant.Id).ToArray();
        var repeated = await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        Assert.AreEqual(0, repeated.Queued);
        Assert.AreEqual(1, repeated.HeldReview);
        Assert.AreEqual(ledgerBefore, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "reports.queued"));
        Assert.AreEqual(heldBefore, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "notice.recipient.held"));
        CollectionAssert.AreEqual(grantIds, (await fixture.Store.ReadAllAsync<PublicNoticeGrant>()).Select(grant => grant.Id).ToArray());
        Assert.AreEqual(0, fixture.Sender.Calls);
        var current = (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!;
        Assert.AreEqual(BatchStatus.Notices, current.Status);
        Assert.IsNull(current.NoticesCompletedAt);
        Assert.IsNull(current.DeleteAfter);
        CollectionAssert.AreEqual(batch.NoticeRecipientIds, current.NoticeRecipientIds);
    }
}
