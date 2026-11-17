using System.Net;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;
using Microsoft.Extensions.Logging;

namespace DavidHome.Lensarr.Core;

/// <summary>Submits optional readiness email through the shared SMTP-only lease, with no application gate during network I/O.</summary>
public sealed class ReadinessDeliveryService(IReportingStore store, IReadinessOutbox outbox, OperationGate gate, CleanupCoordinator coordinator,
    IReportSender sender, ReportingRuntime runtime, TimeProvider clock, SmtpDispatchLease dispatch, SmtpDispatchSession session,
    ILogger<ReadinessDeliveryService> logger, IExceptionDiagnostics diagnostics)
{
    /// <summary>Processes a bounded set of queued readiness messages; never starts cleanup or completes recipient obligations.</summary>
    public async Task ProcessAsync(CancellationToken ct)
    {
        await outbox.RecoverExpiredAsync(clock.GetUtcNow(), ct).ConfigureAwait(false);
        NoticeRecipientEvidence? recipientPeople = null;
        foreach (var expected in await outbox.DueAsync(25, ct).ConfigureAwait(false))
        {
            var owner = await dispatch.TryAcquireAsync(ct).ConfigureAwait(false);
            if (owner is null)
            {
                return;
            }
            DateTimeOffset? deferUntil = null;
            try
            {
                CleanupReadyNotification? claimed;
                CleanupBatch? batch;
                AppSettings settings;
                using (await gate.EnterAccountChangeAsync(ct).ConfigureAwait(false))
                {
                    using (await coordinator.EnterAsync(expected.BatchId, ct).ConfigureAwait(false))
                    {
                        batch = await store.ReadAsync<CleanupBatch>(expected.BatchId, ct).ConfigureAwait(false);
                        var cancellation = await store.ReadAsync<CleanupCancellation>(expected.BatchId, ct).ConfigureAwait(false);
                        if (batch is null || batch.Status != BatchStatus.Ready || batch.Revision != expected.Revision ||
                            batch.CancellationRequestedAt is not null || cancellation?.Revision == batch.Revision)
                        {
                            await UnsentAsync(expected, DeliveryStatus.Cancelled, "This plan no longer needs a readiness notification.", ct).ConfigureAwait(false);
                            continue;
                        }
                        recipientPeople ??= await NoticeRecipientSafety.PeopleAsync(store, ct).ConfigureAwait(false);
                        if (NoticeRecipientSafety.RequiresReview(batch, recipientPeople))
                        {
                            await UnsentAsync(expected, DeliveryStatus.Failed, "Captured recipients changed. Review the plan; readiness email cannot confirm current authorization.", ct).ConfigureAwait(false);
                            continue;
                        }
                        if (batch.NoticeRecipientIds.Any(id => NoticeRecipientSafety.TemporarilyUnavailable(id, recipientPeople, clock.GetUtcNow(), batch)))
                        {
                            await UnsentAsync(expected, DeliveryStatus.Failed, "Captured permissions need fresh verification. Verify them before explicitly retrying this optional email.", ct).ConfigureAwait(false);
                            continue;
                        }
                        settings = await store.ReadAsync<AppSettings>("settings", ct).ConfigureAwait(false) ?? new();
                        if (runtime.DemoMode || string.IsNullOrWhiteSpace(settings.Smtp.Host))
                        {
                            await UnsentAsync(expected, DeliveryStatus.Failed, runtime.DemoMode ? "Email is disabled in demo mode. The plan is ready in the app." :
                                "Email is not configured. Configure SMTP and explicitly retry; the plan remains ready in the app.", ct).ConfigureAwait(false);
                            continue;
                        }
                        claimed = await outbox.TryClaimAsync(expected, batch, settings, owner, clock.GetUtcNow(), ct).ConfigureAwait(false);
                    }
                }
                if (claimed is null)
                {
                    continue;
                }
                var status = DeliveryStatus.Accepted;
                string? error = null;
                Exception? failure = null;
                try
                {
                    await session.SubmitAsync(owner, token => sender.SendAsync(new ReportDelivery
                    {
                        Id = claimed.Id,
                        BatchId = batch.Id,
                        Recipient = claimed.Recipient,
                        Subject = "Cleanup ready for review: " + batch.Name,
                        Html = "<h1>Cleanup ready for review</h1><p>" + WebUtility.HtmlEncode(batch.Name) +
                            " has completed its notice period. Sign in to Lensarr to review the current titles and operations. No deletion will start until you explicitly confirm it.</p>"
                    }, settings.Smtp, token), ct).ConfigureAwait(false);
                }
                catch (SmtpSubmissionException exception)
                {
                    status = DeliveryStatus.Failed;
                    if (exception.Temporary)
                    {
                        deferUntil = dispatch.CooldownUntil(exception.RetryAfter);
                    }
                    error = "SMTP explicitly rejected this optional message before acceptance. Correct the connection or address and explicitly retry; no automatic resend will occur.";
                    failure = exception;
                }
                catch (Exception exception)
                {
                    status = DeliveryStatus.Uncertain;
                    error = "SMTP acceptance is unknown. Verify delivery before explicitly retrying; this optional email will not be resent automatically.";
                    failure = exception;
                }
                // These gates protect only the outcome check/commit. In-flight acceptance cannot be unsent by cancellation.
                using (await gate.EnterAccountChangeAsync(CancellationToken.None).ConfigureAwait(false))
                {
                    using (await coordinator.EnterAsync(claimed.BatchId, CancellationToken.None).ConfigureAwait(false))
                    {
                        if (!await outbox.CompleteAsync(claimed, status, error, owner, clock.GetUtcNow(), CancellationToken.None).ConfigureAwait(false))
                        {
                            logger.LogWarning("Readiness outcome for notification {NotificationId} lost its durable claim; current recovery state was retained.", claimed.Id);
                        }
                    }
                }
                if (failure is not null)
                {
                    if (failure is not (ReportingException or IOException or OperationCanceledException))
                    {
                        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
                    }
                    logger.LogWarning(await diagnostics.SanitizeAsync(failure).ConfigureAwait(false),
                        "Readiness notification {NotificationId} for plan {BatchId} was not confirmed by SMTP.", claimed.Id, claimed.BatchId);
                    if (failure is OperationCanceledException && ct.IsCancellationRequested)
                    {
                        ct.ThrowIfCancellationRequested();
                    }
                }
            }
            finally
            {
                await dispatch.ReleaseAsync(owner, deferUntil, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Recovers only expired SMTP claims; current cross-process sends remain protected.</summary>
    public Task<int> RecoverAsync(CancellationToken ct) => outbox.RecoverExpiredAsync(clock.GetUtcNow(), ct);

    private Task UnsentAsync(CleanupReadyNotification expected, DeliveryStatus status, string error, CancellationToken ct) =>
        store.MutateAsync<CleanupReadyNotification>(expected.Id, current => current is not null && current.Status == DeliveryStatus.Queued &&
            ModelJson.Change(current).Json == ModelJson.Change(expected).Json ? current with { Status = status, Error = error } : current, ct);
}
