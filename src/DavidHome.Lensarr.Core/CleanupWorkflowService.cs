using System.Net.Mail;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Separates notice consent, waiting, readiness and one-use final execution authorization.</summary>
public sealed class CleanupWorkflowService(IReportingStore store, CleanupService cleanup, ICleanupReviewStore reviews,
    OperationGate gate, CleanupCoordinator coordinator, TimeProvider clock)
{
    /// <summary>Enters the notice stage without authorizing deletion or unmonitoring.</summary>
    public async Task<CleanupBatch> StartNoticesAsync(string id, string actor, CancellationToken ct,
        int? noticeDays = null, string? readyEmail = null, bool? expectedRequireNotices = null, bool notifyByEmail = false, int? expectedRevision = null)
    {
        using var preparation = ReportingActivity.Source.StartActivity("cleanup.notices.prepare");
        using var gateWait = ReportingActivity.Source.StartActivity("cleanup.notices.gate");
        using var lease = await gate.EnterAccountChangeAsync(ct).ConfigureAwait(false);
        gateWait?.Stop();
        var batch = await cleanup.RequiredAsync(id, ct).ConfigureAwait(false);
        if (batch.Status != BatchStatus.Draft)
        {
            throw new ReportingException("Prepare notices from a draft plan.", 409);
        }
        if (expectedRevision.HasValue && expectedRevision != batch.Revision)
        {
            throw new ReportingException("The draft revision changed. Reopen the notice setup.", 409);
        }
        var days = noticeDays ?? batch.NoticeDays;
        var email = notifyByEmail ? readyEmail?.Trim() ?? "" : "";
        if (days is < 0 or > 365)
        {
            throw new ReportingException("Choose a waiting period from 0 to 365 days.");
        }
        if (notifyByEmail && (email.Length is 0 or > 254 || !MailAddress.TryCreate(email, out _)))
        {
            throw new ReportingException("Enter a valid readiness email recipient, or turn off email notifications.");
        }
        var settings = await store.ReadAsync<AppSettings>("settings", ct).ConfigureAwait(false) ?? new();
        if (expectedRequireNotices is not null && expectedRequireNotices != settings.RequireNotices)
        {
            throw new ReportingException("The notice requirement changed. Reopen the notice setup to review the current settings.", 409);
        }
        if (email.Length > 0 && string.IsNullOrWhiteSpace(settings.Smtp.Host))
        {
            throw new ReportingException("Configure email in Settings before requesting a readiness email. The in-app ready queue is always available.");
        }
        using (await coordinator.EnterAsync(id, ct).ConfigureAwait(false))
        {
            await cleanup.ThrowIfCancelledAsync(batch, ct).ConfigureAwait(false);
            var draft = batch;
            batch = draft with { Status = BatchStatus.Notices };
            batch.NoticeDays = days;
            batch.ReadyEmail = email;
            batch.NotifyByEmail = notifyByEmail;
            batch.RequireNotices = settings.RequireNotices;
            batch.NoticesStartedAt = clock.GetUtcNow();
            batch.NoticesStartedBy = actor;
            using var recipients = ReportingActivity.Source.StartActivity("cleanup.notices.recipients");
            batch.NoticeRecipientIds = [.. (await NoticeRecipientSafety.PeopleAsync(store, ct).ConfigureAwait(false)).People.Values
                .Where(person => !person.IsSystemIdentity && person.MergedIntoId is null && person.ReportEnabled && LibraryAccessRules.Available(person, clock.GetUtcNow())).Select(person => person.Id)];
            recipients?.Stop();
            if (!batch.RequireNotices)
            {
                await NoticeRecipientSafety.EnsureAsync(store, batch, ct, clock.GetUtcNow()).ConfigureAwait(false);
                batch.NoticesCompletedAt = clock.GetUtcNow();
                batch.DeleteAfter = batch.NoticesCompletedAt.Value.AddDays(days);
                batch.Status = BatchStatus.Waiting;
            }
            await cleanup.CommitNoticePreparationAsync(draft, batch, ct).ConfigureAwait(false);
        }
        return batch;
    }

    /// <summary>Explicitly confirms notices delivered outside the application.</summary>
    public async Task<CleanupBatch> ConfirmNoticesAsync(string id, string actor, CancellationToken ct)
    {
        using var lease = await gate.EnterAsync(ct).ConfigureAwait(false);
        var batch = await cleanup.RequiredAsync(id, ct).ConfigureAwait(false);
        if (batch.Status != BatchStatus.Notices)
        {
            throw new ReportingException("Only a plan in the notice stage can confirm external notices.", 409);
        }
        await CompleteNoticesUnlockedAsync(batch, actor, ct).ConfigureAwait(false);
        await cleanup.AuditAsync(actor, "batch.notices.externally-confirmed", id, ct).ConfigureAwait(false);
        return batch;
    }

    /// <summary>Completes notice obligations once, starting the captured wait without resetting it.</summary>
    public async Task CompleteNoticesUnlockedAsync(CleanupBatch batch, string actor, CancellationToken ct,
        DateTimeOffset? completedAt = null, bool ignoreCancellation = false)
    {
        using var claim = await coordinator.EnterAsync(batch.Id, ct).ConfigureAwait(false);
        if (ignoreCancellation && await cleanup.IsCancellationRequestedAsync(batch, ct).ConfigureAwait(false))
        {
            return;
        }
        await cleanup.ThrowIfCancelledAsync(batch, ct).ConfigureAwait(false);
        if (batch.Status != BatchStatus.Notices || batch.NoticesCompletedAt is not null)
        {
            return;
        }
        await NoticeRecipientSafety.EnsureAsync(store, batch, ct, clock.GetUtcNow()).ConfigureAwait(false);
        batch.NoticesCompletedAt = completedAt ?? clock.GetUtcNow();
        batch.DeleteAfter = batch.NoticesCompletedAt.Value.AddDays(batch.NoticeDays);
        batch.Status = BatchStatus.Waiting;
        await store.WriteAsync(batch, ct).ConfigureAwait(false);
        await cleanup.AuditAsync(actor, "batch.wait.started", batch.Id, ct).ConfigureAwait(false);
    }

    /// <summary>Accepts a durable stop request even while the shared operation gate is busy.</summary>
    public async Task<CleanupBatch> CancelAsync(string id, string actor, CancellationToken ct)
    {
        using var claim = await coordinator.EnterAsync(id, ct).ConfigureAwait(false);
        var batch = await cleanup.RequiredAsync(id, ct).ConfigureAwait(false);
        if (batch.Status is BatchStatus.Completed or BatchStatus.Cancelled)
        {
            return batch;
        }
        var request = await store.ReadAsync<CleanupCancellation>(id, ct).ConfigureAwait(false);
        if (request is null || request.Revision != batch.Revision)
        {
            request = new CleanupCancellation { Id = id, Revision = batch.Revision, RequestedAt = clock.GetUtcNow(), RequestedBy = actor };
            await store.WriteAsync(request, ct).ConfigureAwait(false);
            await cleanup.AuditAsync(actor, "batch.cancellation.requested", id, ct).ConfigureAwait(false);
        }
        batch.CancellationRequestedAt = request.RequestedAt;
        if (batch.Status != BatchStatus.Executing)
        {
            batch.Status = BatchStatus.Cancelled;
        }
        return batch;
    }

    /// <summary>Consumes one current immutable review using only short indexed metadata checks.</summary>
    public Task QueueExecutionAsync(string id, string reviewId, string actor, CancellationToken ct)
    {
        return reviews.ConsumeAsync(id, reviewId, actor, clock.GetUtcNow(), ct);
    }

    /// <summary>Abandons only the matching queued attempt while retaining its consumed authorization marker.</summary>
    public Task ReleaseQueuedAsync(string id, string reviewId, CancellationToken ct)
    {
        return reviews.ReleaseAsync(id, reviewId, clock.GetUtcNow(), ct);
    }
}
