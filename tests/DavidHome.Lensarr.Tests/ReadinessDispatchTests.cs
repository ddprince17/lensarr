using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class ReadinessDispatchTests
{
    [TestMethod]
    public async Task TemporaryReadinessRejectionPacesAllSmtpButOptionalMessageNeedsExplicitRetry()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        var (batch, notification) = await ReadyAsync(fixture);
        fixture.Sender.Send = _ => Task.FromException(new SmtpSubmissionException("Synthetic temporary negative response", true, 451, TimeSpan.FromSeconds(120)));
        await fixture.Lifecycle.ProcessAsync(default);
        Assert.AreEqual(DeliveryStatus.Failed, (await fixture.Store.ReadAsync<CleanupReadyNotification>(notification.Id))!.Status);
        var dispatch = new SmtpDispatchLease(fixture.Store, clock, new() { MinimumIntervalSeconds = 0 });
        Assert.IsNull(await dispatch.TryAcquireAsync(default));
        Assert.AreEqual(clock.Now.AddSeconds(120), (await fixture.Store.ReadAsync<SmtpDispatchState>(SmtpDispatchLease.StateId))!.NextStartAt);
        clock.Now += TimeSpan.FromSeconds(121);
        await fixture.Lifecycle.ProcessAsync(default);
        Assert.AreEqual(1, fixture.Sender.Calls);
        Assert.AreEqual(BatchStatus.Ready, (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.Status);
        fixture.Sender.Send = null;
        await fixture.Lifecycle.RetryAsync(batch.Id, default);
        await fixture.Lifecycle.ProcessAsync(default);
        Assert.AreEqual(2, fixture.Sender.Calls);
        Assert.AreEqual(DeliveryStatus.Accepted, (await fixture.Store.ReadAsync<CleanupReadyNotification>(notification.Id))!.Status);
    }

    [TestMethod]
    public async Task SharedClaimSurvivesSecondInstanceRecoveryAndExpiredClaimNeverBecomesRetryable()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        var (batch, notification) = await ReadyAsync(fixture);
        var options = new SmtpDeliveryOptions { MinimumIntervalSeconds = 2 };
        var lease = new SmtpDispatchLease(fixture.Store, clock, options);
        var owner = (await lease.TryAcquireAsync(default))!;
        var first = new SqliteReadinessOutbox(fixture.DatabasePath);
        var second = new SqliteReadinessOutbox(fixture.DatabasePath);
        var settings = (await fixture.Store.ReadAsync<AppSettings>("settings"))!;
        var claimed = await first.TryClaimAsync(notification, batch, settings, owner, clock.Now, default);
        Assert.IsNotNull(claimed);
        Assert.AreEqual(DeliveryStatus.Sending, claimed.Status);
        Assert.AreEqual(owner, claimed.SmtpClaimId);
        Assert.IsNull(await second.TryClaimAsync(notification, batch, settings, owner, clock.Now, default));
        Assert.AreEqual(0, await second.RecoverExpiredAsync(clock.Now, default));
        Assert.AreEqual(0, (await first.DueAsync(25, default)).Length);
        clock.Now += SmtpDispatchLease.Duration + TimeSpan.FromSeconds(1);
        Assert.AreEqual(1, await second.RecoverExpiredAsync(clock.Now, default));
        Assert.AreEqual(DeliveryStatus.Uncertain, (await fixture.Store.ReadAsync<CleanupReadyNotification>(notification.Id))!.Status);
        Assert.AreEqual(0, (await first.DueAsync(25, default)).Length);
        Assert.IsFalse(await first.CompleteAsync(claimed, DeliveryStatus.Accepted, null, owner, clock.Now, default));
        Assert.IsNull(await first.TryClaimAsync(notification, batch, settings, owner, clock.Now, default));
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

    [DataTestMethod]
    [DataRow("settings")]
    [DataRow("revision")]
    [DataRow("cancel")]
    [DataRow("privacy")]
    [DataRow("stale")]
    public async Task ClaimRereadsCurrentConfigurationPlanAndCapturedPrivacyWithinItsWriteTransaction(string change)
    {
        await using var fixture = new TestFixture();
        var (batch, notification) = await ReadyAsync(fixture);
        var settings = (await fixture.Store.ReadAsync<AppSettings>("settings"))!;
        var lease = new SmtpDispatchLease(fixture.Store, fixture.Clock, new() { MinimumIntervalSeconds = 0 });
        var owner = (await lease.TryAcquireAsync(default))!;
        if (change == "settings")
        {
            await fixture.Store.WriteAsync(settings with { Smtp = settings.Smtp with { Host = "changed.example.test" } });
        }
        else if (change == "revision")
        {
            await fixture.Store.WriteAsync(batch with { Revision = batch.Revision + 1 });
        }
        else if (change == "cancel")
        {
            await fixture.Store.WriteAsync(new CleanupCancellation { Id = batch.Id, Revision = batch.Revision, RequestedAt = fixture.Now });
        }
        else
        {
            var person = (await fixture.Store.ReadAsync<Person>("first"))!;
            await fixture.Store.WriteAsync(change == "privacy" ? person with { LibraryAccessInvalidatedAt = fixture.Now.AddMinutes(1) } :
                person with { LibraryGrants = [new("plex:movies", fixture.Now.AddSeconds(-1))] });
        }
        var outbox = new SqliteReadinessOutbox(fixture.DatabasePath);
        Assert.IsNull(await outbox.TryClaimAsync(notification, batch, settings, owner, fixture.Clock.GetUtcNow(), default));
        Assert.AreEqual(DeliveryStatus.Queued, (await fixture.Store.ReadAsync<CleanupReadyNotification>(notification.Id))!.Status);
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

    [TestMethod]
    public async Task BlockedReadinessSmtpReleasesAllApplicationGatesAndKnownAcceptanceDoesNotUndoConcurrentCancellation()
    {
        await using var fixture = new TestFixture();
        var (batch, notification) = await ReadyAsync(fixture);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Sender.Send = ct =>
        {
            entered.TrySetResult();
            return release.Task.WaitAsync(ct);
        };
        var sending = fixture.Lifecycle.ProcessAsync(default);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            using (await fixture.Gate.EnterAsync().WaitAsync(TimeSpan.FromSeconds(1)))
            {
                using (await fixture.Coordinator.EnterAsync(batch.Id, default).WaitAsync(TimeSpan.FromSeconds(1)))
                {
                    Assert.AreEqual(DeliveryStatus.Sending, (await fixture.Store.ReadAsync<CleanupReadyNotification>(notification.Id))!.Status);
                }
            }
            await fixture.Workflow.CancelAsync(batch.Id, "administrator", default).WaitAsync(TimeSpan.FromSeconds(1));
            await fixture.Lifecycle.ProcessAsync(default).WaitAsync(TimeSpan.FromSeconds(1));
            Assert.AreEqual(1, fixture.Sender.Calls);
            Assert.AreEqual(BatchStatus.Cancelled, (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.Status);
        }
        finally
        {
            release.TrySetResult();
        }
        await sending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(DeliveryStatus.Accepted, (await fixture.Store.ReadAsync<CleanupReadyNotification>(notification.Id))!.Status);
        Assert.AreEqual(BatchStatus.Cancelled, (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.Status);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Length);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<PublicNoticeGrant>()).Length);
        Assert.AreEqual(0, fixture.Plex.Deletes);
    }

    private static async Task<(CleanupBatch Batch, CleanupReadyNotification Notification)> ReadyAsync(TestFixture fixture)
    {
        await fixture.InitializeAsync();
        var original = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1, days: 0, secondRecipient: false);
        await fixture.Store.WriteAsync(original with { ReadyEmail = "administrator@example.test", NotifyByEmail = true });
        await fixture.Workflow.ConfirmNoticesAsync(original.Id, "administrator", default);
        var batch = (await fixture.Store.ReadAsync<CleanupBatch>(original.Id))! with { Status = BatchStatus.Ready, ReadyAt = fixture.Now };
        await fixture.Store.WriteAsync(batch);
        var notification = new CleanupReadyNotification
        {
            Id = CleanupReadyNotification.ForPlan(batch),
            BatchId = batch.Id,
            Revision = batch.Revision,
            Recipient = batch.ReadyEmail,
            CreatedAt = fixture.Now,
            Status = DeliveryStatus.Queued
        };
        await fixture.Store.WriteAsync(notification);
        return (batch, notification);
    }
}
