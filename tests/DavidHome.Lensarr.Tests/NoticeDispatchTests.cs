using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class NoticeDispatchTests
{
    [TestMethod]
    public async Task BlockedSmtpReleasesOperationAndAccountGatesAndAnotherDispatcherCannotResendClaim()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1, secondRecipient: false);
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Sender.Send = ct =>
        {
            entered.TrySetResult();
            return release.Task.WaitAsync(ct);
        };
        var sending = fixture.Reports.SendQueuedAsync(default);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            using (await fixture.Gate.EnterAsync().WaitAsync(TimeSpan.FromSeconds(1)))
            {
                var claim = (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single();
                Assert.AreEqual(DeliveryStatus.Sending, claim.Status);
                Assert.AreEqual(1, claim.SmtpAttemptCount);
                Assert.IsNotNull(claim.SmtpClaimId);
            }
            await fixture.Reports.SendQueuedAsync(default).WaitAsync(TimeSpan.FromSeconds(1));
            Assert.AreEqual(1, fixture.Sender.Calls);
            Assert.IsFalse(sending.IsCompleted);
        }
        finally
        {
            release.TrySetResult();
            await sending;
        }
        Assert.AreEqual(DeliveryStatus.Accepted, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single().Status);
        Assert.AreEqual(BatchStatus.Waiting, (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.Status);
        Assert.AreEqual(1, fixture.Sender.Calls);
    }
}
