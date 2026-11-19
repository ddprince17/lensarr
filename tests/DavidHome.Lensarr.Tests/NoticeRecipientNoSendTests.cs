using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class NoticeRecipientNoSendTests
{
    [TestMethod]
    public async Task FreshSameCanonicalPermissionQueuesWithoutApprovalAndSendsTheCapturedEnvelope()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 2);
        var firstPerson = (await fixture.Store.ReadAsync<Person>("first"))!;
        await fixture.Store.WriteAsync(firstPerson with { LibraryAccessInvalidatedAt = batch.NoticesStartedAt });

        var queued = await fixture.Reports.QueueAsync(batch.Id, "admin", default);

        Assert.AreEqual(2, queued.Queued);
        Assert.AreEqual(0, queued.NotNotified);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<NoticeRecipientAcknowledgement>()).Length);
        var first = (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single(delivery => delivery.PersonId == "first");
        Assert.IsNotNull(first.CurrentNoticeScopeCapture);
        Assert.IsNull(first.RecipientAcknowledgementId);
        Assert.AreEqual(0, fixture.Sender.Calls);

        await fixture.Reports.SendQueuedAsync(default);

        Assert.AreEqual(2, fixture.Sender.Calls);
        Assert.IsTrue((await fixture.Store.ReadAllAsync<ReportDelivery>()).All(delivery => delivery.Status == DeliveryStatus.Accepted));
    }

    [TestMethod]
    public async Task UnsafeRecipientIsNotNotifiedAndWaitStartsAfterLastAcceptedNotice()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1, days: 2);
        var unsafePerson = (await fixture.Store.ReadAsync<Person>("first"))!;
        await fixture.Store.WriteAsync(unsafePerson with { LibraryAccessConfirmed = false, AllowedLibraryIds = [] });

        var queued = await fixture.Reports.QueueAsync(batch.Id, "admin", default);

        Assert.AreEqual(1, queued.Queued);
        Assert.AreEqual(1, queued.NotNotified);
        Assert.AreEqual(0, queued.HeldReview);
        Assert.AreEqual(0, queued.HeldBlocked);
        Assert.AreEqual(0, fixture.Sender.Calls);
        var excluded = (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single(delivery => delivery.PersonId == "first");
        Assert.AreEqual(DeliveryStatus.Excluded, excluded.Status);
        Assert.AreEqual(NoticeExclusionReason.CurrentFactsUnavailable, excluded.ExclusionReason);
        Assert.IsNull(excluded.PublicNoticeGrantId);
        Assert.AreEqual("", excluded.NoticeContentCiphertext);
        Assert.IsNull(excluded.RecipientAcknowledgementId);
        Assert.IsNull(excluded.CurrentNoticeScopeCapture);
        var beforeSend = (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!;
        Assert.AreEqual(BatchStatus.Notices, beforeSend.Status);
        Assert.IsNull(beforeSend.NoticesCompletedAt);
        Assert.IsNull(beforeSend.DeleteAfter);

        clock.Now = clock.Now.AddMinutes(5);
        await fixture.Reports.SendQueuedAsync(default);

        var accepted = (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single(delivery => delivery.PersonId == "second");
        Assert.AreEqual(DeliveryStatus.Accepted, accepted.Status);
        var waiting = (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!;
        Assert.AreEqual(BatchStatus.Waiting, waiting.Status);
        Assert.AreEqual(accepted.SentAt, waiting.NoticesCompletedAt);
        Assert.AreEqual(accepted.SentAt!.Value.AddDays(2), waiting.DeleteAfter);
        Assert.IsTrue(waiting.DeleteAfter > excluded.ExcludedAt);
    }

    [TestMethod]
    public async Task AllUnsafeRecipientsRemainInNoticesWithoutSMTPOrDeadline()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1, days: 2);
        foreach (var id in batch.NoticeRecipientIds)
        {
            var person = (await fixture.Store.ReadAsync<Person>(id))!;
            await fixture.Store.WriteAsync(person with { ReportEnabled = false });
        }

        var queued = await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        await fixture.Reports.SendQueuedAsync(default);

        Assert.AreEqual(0, queued.Queued);
        Assert.AreEqual(2, queued.NotNotified);
        Assert.AreEqual(0, fixture.Sender.Calls);
        var current = (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!;
        Assert.AreEqual(BatchStatus.Notices, current.Status);
        Assert.IsNull(current.NoticesCompletedAt);
        Assert.IsNull(current.DeleteAfter);
        Assert.IsTrue((await fixture.Store.ReadAllAsync<ReportDelivery>()).All(delivery => delivery.Status == DeliveryStatus.Excluded));
    }

    [TestMethod]
    public async Task LaterUnsafeFactsNeverRewritePreviouslyQueuedCapabilityOrEnvelope()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1);
        var person = (await fixture.Store.ReadAsync<Person>("first"))!;
        await fixture.Store.WriteAsync(person with { LibraryAccessInvalidatedAt = batch.NoticesStartedAt });

        var queued = await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        Assert.AreEqual(2, queued.Queued);
        var original = (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single(delivery => delivery.PersonId == "first");
        var originalGrant = await fixture.Store.ReadAsync<PublicNoticeGrant>(original.PublicNoticeGrantId!);
        Assert.IsNotNull(originalGrant);

        person = (await fixture.Store.ReadAsync<Person>("first"))!;
        await fixture.Store.WriteAsync(person with { LibraryAccessConfirmed = false, AllowedLibraryIds = [] });
        var repeated = await fixture.Reports.QueueAsync(batch.Id, "admin", default);

        Assert.AreEqual(0, repeated.Queued);
        Assert.AreEqual(2, repeated.AlreadyPrepared);
        var retained = (await fixture.Store.ReadAsync<ReportDelivery>(original.Id))!;
        Assert.AreEqual(ModelJson.Change(original).Json, ModelJson.Change(retained).Json);
        var retainedGrant = await fixture.Store.ReadAsync<PublicNoticeGrant>(originalGrant!.Id);
        Assert.IsNotNull(retainedGrant);
        Assert.AreEqual(ModelJson.Change(originalGrant).Json, ModelJson.Change(retainedGrant!).Json);
        Assert.AreEqual(0, fixture.Sender.Calls);
    }
}
