using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class StartupRecoveryTests
{
    [TestMethod]
    public async Task BackgroundRecoveryRetainsUncertaintyAndCancellationWithoutReplayingAuthorizationOrSends()
    {
        await using var fixture = new StartupApplicationFixture();
        var before = DateTimeOffset.UtcNow.AddMinutes(-10);
        await fixture.SeedAsync(store => store.CommitAsync([
            ModelJson.Change(new CleanupBatch
            {
                Id = "queued", Revision = 1, Status = BatchStatus.Queued,
                ExecutionReviewId = "consumed-review", ExecutionConfirmedAt = before, ExecutionConfirmedBy = "Synthetic admin",
                Targets = [new CleanupTarget { ItemKey = "queued-item", ExecutionIncluded = true, Actions = [new CleanupAction { Kind = "delete" }] }]
            }),
            ModelJson.Change(new CleanupBatch
            {
                Id = "executing", Revision = 2, Status = BatchStatus.Executing,
                Targets = [
                    new CleanupTarget { ItemKey = "attempted", Status = TargetStatus.Uncertain, AttemptedAt = before,
                        Actions = [new CleanupAction { Kind = "unmonitor", Status = "uncertain", AttemptedAt = before }] },
                    new CleanupTarget { ItemKey = "unattempted", Status = TargetStatus.Pending,
                        Actions = [new CleanupAction { Kind = "delete", Status = "pending" }] }
                ]
            }),
            ModelJson.Change(new CleanupCancellation { Id = "executing", Revision = 2, RequestedAt = before, RequestedBy = "Synthetic admin" }),
            ModelJson.Change(new CleanupBatch { Id = "notices", Revision = 1, Status = BatchStatus.Notices }),
            ModelJson.Change(new CleanupBatch { Id = "ready", Revision = 1, Status = BatchStatus.Ready }),
            ModelJson.Change(new ReportDelivery { Id = "sending", BatchId = "notices", BatchRevision = 1, Status = DeliveryStatus.Sending }),
            ModelJson.Change(new ReportDelivery { Id = "queued-mail", BatchId = "notices", BatchRevision = 1, Status = DeliveryStatus.Queued }),
            ModelJson.Change(new CleanupReadyNotification { Id = "sending-ready", BatchId = "ready", Revision = 1, Status = DeliveryStatus.Sending }),
            ModelJson.Change(new AppSettings { Smtp = new SmtpSettings { Host = "synthetic.invalid" } }),
            ModelJson.Change(new SyncRun { Id = "interrupted-import", Status = SyncRunStatus.Running, QueuedAt = before })
        ]));
        await fixture.StartAsync();
        foreach (var phase in new[] { "identity", "reporting", "sync-recovery", "cleanup-recovery", "report-recovery" })
        {
            await fixture.Control.EnteredAsync(phase);
            Assert.AreEqual(0, fixture.Sender.Calls);
            Assert.AreEqual(0, fixture.Plex.Deletes);
            fixture.Control.Release(phase);
        }
        await fixture.Control.EnteredAsync("notification-recovery");
        var queued = (await fixture.Store.ReadAsync<CleanupBatch>("queued"))!;
        Assert.AreEqual(BatchStatus.Ready, queued.Status);
        Assert.IsNull(queued.ExecutionReviewId);
        Assert.IsNull(queued.ExecutionConfirmedAt);
        Assert.IsNull(queued.ExecutionConfirmedBy);
        Assert.AreEqual(0, queued.Targets[0].Actions.Count);
        Assert.IsFalse(queued.Targets[0].ExecutionIncluded);
        var interrupted = (await fixture.Store.ReadAsync<CleanupBatch>("executing"))!;
        Assert.AreEqual(BatchStatus.Cancelled, interrupted.Status);
        Assert.AreEqual(TargetStatus.Uncertain, interrupted.Targets[0].Status);
        Assert.AreEqual("uncertain", interrupted.Targets[0].Actions[0].Status);
        Assert.AreEqual(before, interrupted.Targets[0].Actions[0].AttemptedAt);
        Assert.AreEqual(TargetStatus.Skipped, interrupted.Targets[1].Status);
        Assert.AreEqual("skipped", interrupted.Targets[1].Actions[0].Status);
        Assert.AreEqual(DeliveryStatus.Uncertain, (await fixture.Store.ReadAsync<ReportDelivery>("sending"))!.Status);
        Assert.AreEqual(DeliveryStatus.Queued, (await fixture.Store.ReadAsync<ReportDelivery>("queued-mail"))!.Status);
        Assert.AreEqual(SyncRunStatus.Interrupted, (await fixture.Store.ReadAsync<SyncRun>("interrupted-import"))!.Status);
        Assert.AreEqual(0, fixture.Sender.Calls);
        fixture.Control.Release("notification-recovery");
        Assert.IsTrue(await fixture.State.WaitAsync(default).WaitAsync(TimeSpan.FromSeconds(15)));
        var iterationFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Worker.Enqueue((_, _) =>
        {
            iterationFinished.TrySetResult();
            return Task.CompletedTask;
        });
        await iterationFinished.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.AreEqual(DeliveryStatus.Uncertain, (await fixture.Store.ReadAsync<CleanupReadyNotification>("sending-ready"))!.Status);
        Assert.AreEqual(DeliveryStatus.Uncertain, (await fixture.Store.ReadAsync<ReportDelivery>("sending"))!.Status);
        Assert.AreEqual(DeliveryStatus.Accepted, (await fixture.Store.ReadAsync<ReportDelivery>("queued-mail"))!.Status);
        Assert.AreEqual("queued-mail", fixture.Sender.Delivery!.Id);
        Assert.AreEqual(1, fixture.Sender.Calls, "Only a truly queued, previously unattempted message may send after recovery.");
        Assert.AreEqual(0, fixture.Plex.Deletes);
        Assert.AreEqual(0, fixture.Plex.Unmonitors);
    }
}
