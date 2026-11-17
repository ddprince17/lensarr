using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class NoticeDispatchRetryTests
{
    [TestMethod]
    public async Task ProvenTemporaryRejectionDefersAcrossRecipientsAndRetainsImmutableMailAndCapabilities()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock, smtpDelivery: new() { MinimumIntervalSeconds = 2 });
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1);
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        var original = (await fixture.Store.ReadAllAsync<ReportDelivery>()).ToDictionary(delivery => delivery.Id);
        var grants = (await fixture.Store.ReadAllAsync<PublicNoticeGrant>()).Select(grant => ModelJson.Change(grant).Json).ToArray();
        fixture.Sender.Send = _ => fixture.Sender.Calls == 1
            ? Task.FromException(new SmtpSubmissionException("Untrusted provider detail must not become status copy.", true, 450, TimeSpan.FromSeconds(90), reason: SmtpFailureReason.Recipient))
            : Task.CompletedTask;
        await fixture.Reports.SendQueuedAsync(default);
        Assert.AreEqual(1, fixture.Sender.Calls);
        var deferred = (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single(delivery => delivery.Status == DeliveryStatus.Deferred);
        Assert.AreEqual(clock.Now.AddSeconds(90), deferred.NextAttemptAt);
        Assert.AreEqual(450, deferred.SmtpStatusCode);
        Assert.IsFalse(deferred.Error!.Contains("Untrusted provider detail", StringComparison.Ordinal));
        Assert.AreEqual(original[deferred.Id].NoticeContentCiphertext, deferred.NoticeContentCiphertext);
        Assert.AreEqual(BatchStatus.Notices, (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.Status);
        clock.Now += TimeSpan.FromSeconds(89);
        await fixture.Reports.SendQueuedAsync(default);
        Assert.AreEqual(1, fixture.Sender.Calls);
        clock.Now += TimeSpan.FromSeconds(1);
        await fixture.Reports.SendQueuedAsync(default);
        Assert.AreEqual(2, fixture.Sender.Calls);
        clock.Now += TimeSpan.FromSeconds(2);
        await fixture.Reports.SendQueuedAsync(default);
        Assert.AreEqual(3, fixture.Sender.Calls);
        var deliveries = await fixture.Store.ReadAllAsync<ReportDelivery>();
        Assert.IsTrue(deliveries.All(delivery => delivery.Status == DeliveryStatus.Accepted));
        Assert.AreEqual(2, deliveries.Single(delivery => delivery.Id == deferred.Id).SmtpAttemptCount);
        Assert.IsTrue(deliveries.All(delivery => delivery.NoticeContentCiphertext == original[delivery.Id].NoticeContentCiphertext));
        CollectionAssert.AreEqual(grants, (await fixture.Store.ReadAllAsync<PublicNoticeGrant>()).Select(grant => ModelJson.Change(grant).Json).ToArray());
        var completed = (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!;
        Assert.AreEqual(clock.Now, completed.NoticesCompletedAt);
        Assert.AreEqual(clock.Now.AddDays(batch.NoticeDays), completed.DeleteAfter);
    }

    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task PermanentRejectionAndAmbiguousTransportNeverRetryAutomatically(bool knownRejection)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1, secondRecipient: false);
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        fixture.Sender.Send = _ => Task.FromException(knownRejection
            ? new SmtpSubmissionException("Rejected", false, 550, reason: SmtpFailureReason.Recipient)
            : new IOException("Connection lost after possible acceptance"));
        await fixture.Reports.SendQueuedAsync(default);
        await fixture.Reports.SendQueuedAsync(default);
        var delivery = (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single();
        Assert.AreEqual(knownRejection ? DeliveryStatus.Failed : DeliveryStatus.Uncertain, delivery.Status);
        Assert.IsNull(delivery.NextAttemptAt);
        Assert.AreEqual(1, delivery.SmtpAttemptCount);
        Assert.AreEqual(1, fixture.Sender.Calls);
        Assert.IsNull((await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.NoticesCompletedAt);
    }

    [TestMethod]
    public void RetryCalculationHonorsAttemptCapStructuredHintBackoffAndOriginalDeadline()
    {
        var now = DateTimeOffset.UtcNow;
        var options = new SmtpDeliveryOptions();
        Assert.AreEqual(now.AddSeconds(60), NoticeRetryPolicy.NextAttemptAt(now, options, 1, null, null));
        Assert.AreEqual(now.AddSeconds(120), NoticeRetryPolicy.NextAttemptAt(now, options, 2, null, null));
        Assert.AreEqual(now.AddSeconds(90), NoticeRetryPolicy.NextAttemptAt(now, options, 1, TimeSpan.FromSeconds(90), null));
        Assert.IsNull(NoticeRetryPolicy.NextAttemptAt(now, options, 5, null, null));
        Assert.IsNull(NoticeRetryPolicy.NextAttemptAt(now, options, 1, null, now.AddSeconds(60)));
        Assert.IsNull(NoticeRetryPolicy.NextAttemptAt(now, options, 1, TimeSpan.FromDays(2), null));
        Assert.IsNull(NoticeRetryPolicy.NextAttemptAt(now, options, 1, TimeSpan.FromSeconds(-1), null));
    }
}
