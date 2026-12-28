using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Records due plans and submits optional readiness email without ever authorizing execution.</summary>
public sealed class CleanupLifecycleService(IReportingStore store, OperationGate gate, CleanupCoordinator coordinator,
    CleanupService cleanup, TimeProvider clock, ReadinessDeliveryService delivery)
{
    /// <summary>Finalizes accepted cancellations, records readiness once and processes its optional outbox.</summary>
    public async Task ProcessAsync(CancellationToken ct)
    {
        using (await gate.EnterAsync(ct).ConfigureAwait(false))
        {
            NoticeRecipientEvidence? recipientPeople = null;
            foreach (var batch in await store.ReadAllAsync<CleanupBatch>(ct).ConfigureAwait(false))
            {
                using var claim = await coordinator.EnterAsync(batch.Id, ct).ConfigureAwait(false);
                var cancellation = await store.ReadAsync<CleanupCancellation>(batch.Id, ct).ConfigureAwait(false);
                if (cancellation?.Revision == batch.Revision && batch.Status is not (BatchStatus.Completed or BatchStatus.Cancelled or BatchStatus.Executing))
                {
                    batch.Status = BatchStatus.Cancelled;
                    batch.CancellationRequestedAt = cancellation.RequestedAt;
                    batch.FinishedAt = clock.GetUtcNow();
                    batch.WorkflowMessage = "Plan cancelled. Already accepted notices remain sent; no further operations will start.";
                    foreach (var target in batch.Targets.Where(target => target.Status == TargetStatus.Pending))
                    {
                        target.Status = TargetStatus.Skipped;
                        target.Result = "Cancelled before any provider operation for this title.";
                        foreach (var action in target.Actions.Where(action => action.Status == "pending"))
                        {
                            action.Status = "skipped";
                            action.Result = "Cancelled before this operation was started.";
                        }
                    }
                    await store.WriteAsync(batch, ct).ConfigureAwait(false);
                }
                if (batch.Status != BatchStatus.Waiting || batch.NoticesCompletedAt is null || batch.DeleteAfter is null || batch.DeleteAfter > clock.GetUtcNow())
                {
                    continue;
                }
                if (batch.NoticeRecipientIds.Length > 0)
                {
                    recipientPeople ??= await NoticeRecipientSafety.PeopleAsync(store, ct).ConfigureAwait(false);
                    if (!await NoticeRecipientSafety.CurrentReadinessAsync(store, batch, recipientPeople, clock.GetUtcNow(), ct).ConfigureAwait(false))
                    {
                        const string message = "The wait has ended. Sync the media server and verify recipient permissions in People. If the original recipients or their access changed, cancel this plan and prepare new notices.";
                        if (batch.WorkflowMessage != message)
                        {
                            batch.WorkflowMessage = message;
                            await store.WriteAsync(batch, ct).ConfigureAwait(false);
                        }
                        continue;
                    }
                }
                batch.WorkflowMessage = null;
                batch.Status = BatchStatus.Ready;
                batch.ReadyAt = clock.GetUtcNow();
                var changes = new List<StoredChange> { ModelJson.Change(batch) };
                if (batch.ReadyEmail.Length > 0 && await store.ReadAsync<CleanupReadyNotification>(CleanupReadyNotification.ForPlan(batch), ct).ConfigureAwait(false) is null)
                {
                    changes.Add(ModelJson.Change(new CleanupReadyNotification
                    {
                        Id = CleanupReadyNotification.ForPlan(batch),
                        BatchId = batch.Id,
                        Revision = batch.Revision,
                        Recipient = batch.ReadyEmail,
                        CreatedAt = clock.GetUtcNow(),
                        Status = DeliveryStatus.Queued
                    }));
                }
                await store.CommitAsync(changes, ct).ConfigureAwait(false);
                await cleanup.AuditAsync("system", "batch.ready-for-review", batch.Id, ct).ConfigureAwait(false);
            }
        }
        await delivery.ProcessAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Explicitly retries an optional readiness email after the administrator verifies delivery.</summary>
    public async Task RetryAsync(string batchId, CancellationToken ct)
    {
        using var lease = await gate.EnterAsync(ct).ConfigureAwait(false);
        var batch = await cleanup.RequiredAsync(batchId, ct).ConfigureAwait(false);
        if (batch.Status != BatchStatus.Ready)
        {
            throw new ReportingException("Only a ready plan can send a readiness email.", 409);
        }
        var notification = await store.ReadAsync<CleanupReadyNotification>(CleanupReadyNotification.ForPlan(batch), ct).ConfigureAwait(false)
            ?? throw new ReportingException("This plan did not request a readiness email.", 404);
        if (notification.Status is not (DeliveryStatus.Failed or DeliveryStatus.Uncertain))
        {
            throw new ReportingException("This readiness email is already queued or accepted.", 409);
        }
        notification.Status = DeliveryStatus.Queued;
        notification.Error = null;
        await store.WriteAsync(notification, ct).ConfigureAwait(false);
    }

    /// <summary>Retains uncertainty after an interrupted readiness email without resending it.</summary>
    public async Task RecoverAsync(CancellationToken ct)
    {
        await delivery.RecoverAsync(ct).ConfigureAwait(false);
    }
}
