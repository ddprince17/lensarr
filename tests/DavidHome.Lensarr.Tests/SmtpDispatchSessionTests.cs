using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class SmtpDispatchSessionTests
{
    [TestMethod]
    public async Task TimerDrivenRenewalRetainsOwnershipAndTransportDeadlineBecomesUncertainWithoutResubmission()
    {
        var clock = new DispatchTestClock(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1, secondRecipient: false);
        await fixture.Reports.QueueAsync(batch.Id, "administrator", default);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Sender.Send = ct =>
        {
            entered.TrySetResult();
            return Task.Delay(Timeout.InfiniteTimeSpan, ct);
        };
        var dispatch = fixture.Reports.SendQueuedAsync(default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var deadline = await clock.ScheduledAsync(TimeSpan.FromSeconds(60));
        var first = (await fixture.Store.ReadAsync<SmtpDispatchState>(SmtpDispatchLease.StateId))!;
        clock.Fire(await clock.ScheduledAsync(TimeSpan.FromSeconds(20)));
        _ = await clock.ScheduledAsync(TimeSpan.FromSeconds(20));
        var renewed = (await fixture.Store.ReadAsync<SmtpDispatchState>(SmtpDispatchLease.StateId))!;
        Assert.AreEqual(first.Owner, renewed.Owner);
        Assert.IsTrue(renewed.LeaseUntil > first.LeaseUntil);
        clock.Fire(deadline);
        await dispatch.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(DeliveryStatus.Uncertain, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single().Status);
        await fixture.Reports.SendQueuedAsync(default);
        Assert.AreEqual(1, fixture.Sender.Calls);
        Assert.AreEqual(BatchStatus.Notices, (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.Status);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task HostCancellationOrLostRenewalOwnershipStopsTransportAndDoesNotRetry(bool lostOwnership)
    {
        var clock = new DispatchTestClock(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1, secondRecipient: false);
        await fixture.Reports.QueueAsync(batch.Id, "administrator", default);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Sender.Send = ct =>
        {
            entered.TrySetResult();
            return Task.Delay(Timeout.InfiniteTimeSpan, ct);
        };
        using var cancellation = new CancellationTokenSource();
        var dispatch = fixture.Reports.SendQueuedAsync(cancellation.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (lostOwnership)
        {
            var state = (await fixture.Store.ReadAsync<SmtpDispatchState>(SmtpDispatchLease.StateId))!;
            await fixture.Store.WriteAsync(state with { Owner = "other-dispatcher" });
            clock.Fire(await clock.ScheduledAsync(TimeSpan.FromSeconds(20)));
        }
        else
        {
            await cancellation.CancelAsync();
        }
        if (lostOwnership)
        {
            await dispatch.WaitAsync(TimeSpan.FromSeconds(5));
        }
        else
        {
            await Assert.ThrowsExceptionAsync<TaskCanceledException>(() => dispatch.WaitAsync(TimeSpan.FromSeconds(5)));
        }
        var delivery = (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single();
        Assert.IsTrue(delivery.Status is DeliveryStatus.Uncertain or DeliveryStatus.Sending);
        Assert.AreEqual(1, delivery.SmtpAttemptCount);
        Assert.IsNotNull(delivery.SmtpClaimId);
        await fixture.Reports.SendQueuedAsync(default);
        Assert.AreEqual(1, fixture.Sender.Calls);
        Assert.AreEqual(BatchStatus.Notices, (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.Status);
    }
}
