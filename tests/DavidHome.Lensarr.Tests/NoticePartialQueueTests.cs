using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class NoticePartialQueueTests
{
    [TestMethod]
    public async Task QueueResultKeepsBlockedIdentitySeparateFromIndependentReviewFlag()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1, recipientCount: 4);
        var first = (await fixture.Store.ReadAsync<Person>("first"))!;
        await fixture.Store.WriteAsync(first with { LibraryAccessInvalidatedAt = batch.NoticesStartedAt!.Value.AddTicks(1) });
        var missingEmail = (await fixture.Store.ReadAsync<Person>("second"))!;
        await fixture.Store.WriteAsync(missingEmail with { Email = null });
        await fixture.Store.WriteAsync(new Person { Id = "recipient-3", Name = "Changed captured identity", MergedIntoId = "first" });
        var before = await fixture.Queries.NoticePreparationAsync(batch.Id, DateTimeOffset.UtcNow);
        Assert.AreEqual(1, before.Summary.Eligible);
        Assert.AreEqual(1, before.Summary.HeldReview);
        Assert.AreEqual(1, before.Summary.HeldBlocked);
        Assert.AreEqual(1, before.Summary.Excludable);

        var queued = await fixture.Reports.QueueAsync(batch.Id, "admin", default);

        Assert.AreEqual(1, queued.Queued);
        Assert.AreEqual(1, queued.ExcludedMissingEmail);
        Assert.AreEqual(1, queued.HeldReview);
        Assert.AreEqual(1, queued.HeldBlocked);
        var after = await fixture.Queries.NoticeRecipientStatusesAsync(batch.Id, new() { PageSize = 10 }, DateTimeOffset.UtcNow);
        Assert.AreEqual(queued.HeldReview, after.Summary.HeldReview);
        Assert.AreEqual(queued.HeldBlocked, after.Summary.HeldBlocked);
        var blocked = after.Items.Single(row => row.PersonId == "recipient-3");
        Assert.AreEqual("heldBlocked", blocked.Disposition);
        Assert.AreEqual("identityChanged", blocked.Reason);
        Assert.IsTrue(blocked.RequiresReview);
        Assert.IsFalse(blocked.CanApprove);
        Assert.IsNull(blocked.Report);
        var held = (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single(row => row.PersonId == blocked.PersonId);
        Assert.AreEqual(0, held.SmtpAttemptCount);
        Assert.IsTrue(held.PreparationReviewRequired);
        Assert.IsNull(held.PublicNoticeGrantId);
        Assert.AreEqual("", held.NoticeContentCiphertext);
        var repeated = await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        Assert.AreEqual(0, repeated.Queued);
        Assert.AreEqual(1, repeated.HeldReview);
        Assert.AreEqual(1, repeated.HeldBlocked);
    }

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
