using System.Net;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;
using Microsoft.Extensions.Logging;

namespace DavidHome.Lensarr.Core;

/// <summary>Records due plans and submits optional readiness email without ever authorizing execution.</summary>
public sealed class CleanupLifecycleService(IReportingStore store, OperationGate gate, CleanupCoordinator coordinator,
    CleanupService cleanup, IReportSender sender, ReportingRuntime runtime, TimeProvider clock,
    ILogger<CleanupLifecycleService> logger, IExceptionDiagnostics diagnostics)
{
    /// <summary>Finalizes accepted cancellations, records readiness once and processes its optional outbox.</summary>
    public async Task ProcessAsync(CancellationToken ct)
    {
        using var lease = await gate.EnterAsync(ct).ConfigureAwait(false);
        Dictionary<string, Person>? recipientPeople = null;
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
                if ((NoticeRecipientSafety.RequiresReview(batch, recipientPeople) || batch.NoticeRecipientIds.Any(id => NoticeRecipientSafety.TemporarilyUnavailable(id, recipientPeople, clock.GetUtcNow(), batch))))
                {
                    continue;
                }
            }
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
        var settings = await store.ReadAsync<AppSettings>("settings", ct).ConfigureAwait(false) ?? new();
        foreach (var notification in (await store.ReadAllAsync<CleanupReadyNotification>(ct).ConfigureAwait(false))
            .Where(notification => notification.Status == DeliveryStatus.Queued))
        {
            CleanupBatch batch;
            using (await coordinator.EnterAsync(notification.BatchId, ct).ConfigureAwait(false))
            {
                batch = await cleanup.RequiredAsync(notification.BatchId, ct).ConfigureAwait(false);
                if (batch.Status != BatchStatus.Ready || batch.Revision != notification.Revision || batch.CancellationRequestedAt is not null)
                {
                    notification.Status = DeliveryStatus.Cancelled;
                    notification.Error = "This plan no longer needs a readiness notification.";
                    await store.WriteAsync(notification, ct).ConfigureAwait(false);
                    continue;
                }
                recipientPeople ??= await NoticeRecipientSafety.PeopleAsync(store, ct).ConfigureAwait(false);
                if ((NoticeRecipientSafety.RequiresReview(batch, recipientPeople) || batch.NoticeRecipientIds.Any(id => NoticeRecipientSafety.TemporarilyUnavailable(id, recipientPeople, clock.GetUtcNow(), batch))))
                {
                    notification.Status = DeliveryStatus.Failed;
                    notification.Error = "A captured recipient requires a new notice revision before readiness can be confirmed.";
                    await store.WriteAsync(notification, ct).ConfigureAwait(false);
                    continue;
                }
                if (runtime.DemoMode || string.IsNullOrWhiteSpace(settings.Smtp.Host))
                {
                    notification.Status = DeliveryStatus.Failed;
                    notification.Error = runtime.DemoMode ? "Email is disabled in demo mode. The plan is ready in the app." :
                        "Email is not configured. Configure SMTP and retry this readiness email; the plan remains ready in the app.";
                    await store.WriteAsync(notification, ct).ConfigureAwait(false);
                    continue;
                }
                notification.Status = DeliveryStatus.Sending;
                await store.WriteAsync(notification, ct).ConfigureAwait(false);
            }
            try
            {
                await sender.SendAsync(new ReportDelivery
                {
                    Id = notification.Id,
                    BatchId = batch.Id,
                    Recipient = notification.Recipient,
                    Subject = "Cleanup ready for review: " + batch.Name,
                    Html = "<h1>Cleanup ready for review</h1><p>" + WebUtility.HtmlEncode(batch.Name) +
                        " has completed its notice period. Sign in to Lensarr to review the current titles and operations. No deletion will start until you explicitly confirm it.</p>"
                }, settings.Smtp, ct).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                notification.Status = DeliveryStatus.Uncertain;
                notification.Error = "SMTP did not confirm acceptance. Verify delivery before explicitly retrying; this email will not be resent automatically.";
                await store.WriteAsync(notification, CancellationToken.None).ConfigureAwait(false);
                if (exception is not (ReportingException or IOException) && !(exception is OperationCanceledException && !ct.IsCancellationRequested))
                {
                    throw;
                }
                logger.LogWarning(await diagnostics.SanitizeAsync(exception).ConfigureAwait(false),
                    "Readiness notification {NotificationId} for plan {BatchId} was not confirmed by SMTP.", notification.Id, batch.Id);
                continue;
            }
            notification.Status = DeliveryStatus.Accepted;
            notification.SentAt = clock.GetUtcNow();
            notification.Error = null;
            await store.WriteAsync(notification, CancellationToken.None).ConfigureAwait(false);
        }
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
        foreach (var notification in (await store.ReadAllAsync<CleanupReadyNotification>(ct).ConfigureAwait(false))
            .Where(notification => notification.Status == DeliveryStatus.Sending))
        {
            notification.Status = DeliveryStatus.Uncertain;
            notification.Error = "The application stopped during readiness email submission. Verify delivery before retrying.";
            await store.WriteAsync(notification, ct).ConfigureAwait(false);
        }
    }
}
