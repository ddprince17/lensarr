using System.Net.Mail;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Separates notice consent, waiting, readiness and one-use final execution authorization.</summary>
public sealed class CleanupWorkflowService(IReportingStore store, CatalogService catalog, CleanupService cleanup,
    SyncService sync, OperationGate gate, CleanupCoordinator coordinator, TimeProvider clock)
{
    /// <summary>Enters the notice stage without authorizing deletion or unmonitoring.</summary>
    public async Task<CleanupBatch> StartNoticesAsync(string id, string actor, CancellationToken ct,
        int? noticeDays = null, string? readyEmail = null, bool? expectedRequireNotices = null, bool notifyByEmail = false)
    {
        using var lease = await gate.EnterAsync(ct).ConfigureAwait(false);
        var batch = await cleanup.RequiredAsync(id, ct).ConfigureAwait(false);
        if (batch.Status != BatchStatus.Draft)
        {
            throw new ReportingException("Prepare notices from a draft plan.", 409);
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
        var preview = await cleanup.PreviewSelectionsAsync(batch.Policy, batch.Targets.Select(target => target.ItemKey).ToArray(), ct, batch.Id).ConfigureAwait(false);
        if (batch.Targets.Any(target => !preview.Any(candidate => candidate.Eligible &&
            candidate.Metrics.Item.Key == target.ItemKey && candidate.Metrics.Item.Fingerprint == target.Fingerprint)))
        {
            throw new ReportingException("The draft changed or contains an ineligible title. Refresh candidates and create a new draft.", 409);
        }
        using (await coordinator.EnterAsync(id, ct).ConfigureAwait(false))
        {
            await cleanup.ThrowIfCancelledAsync(batch, ct).ConfigureAwait(false);
            batch.Status = BatchStatus.Notices;
            batch.NoticeDays = days;
            batch.ReadyEmail = email;
            batch.NotifyByEmail = notifyByEmail;
            batch.RequireNotices = settings.RequireNotices;
            batch.NoticesStartedAt = clock.GetUtcNow();
            batch.NoticesStartedBy = actor;
            batch.NoticeRecipientIds = [.. (await NoticeRecipientSafety.PeopleAsync(store, ct).ConfigureAwait(false)).People.Values
                .Where(person => !person.IsSystemIdentity && person.MergedIntoId is null && person.ReportEnabled && LibraryAccessRules.Available(person, clock.GetUtcNow())).Select(person => person.Id)];
            await store.WriteAsync(batch, ct).ConfigureAwait(false);
        }
        if (!batch.RequireNotices)
        {
            await CompleteNoticesUnlockedAsync(batch, actor, ct).ConfigureAwait(false);
        }
        await cleanup.AuditAsync(actor, "batch.notices.prepared", id, ct).ConfigureAwait(false);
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

    /// <summary>Refreshes provider imports and creates a short-lived exact final action review.</summary>
    public async Task<CleanupExecutionReview> ReviewAsync(string id, CancellationToken ct)
    {
        using var lease = await gate.EnterAsync(ct).ConfigureAwait(false);
        var batch = await cleanup.RequiredAsync(id, ct).ConfigureAwait(false);
        RequireReady(batch);
        await NoticeRecipientSafety.EnsureAsync(store, batch, ct, clock.GetUtcNow()).ConfigureAwait(false);
        await sync.RefreshUnlockedAsync(ct, "administrator", "cleanup-review").ConfigureAwait(false);
        await cleanup.ThrowIfCancelledAsync(batch, ct).ConfigureAwait(false);
        var review = await BuildReviewAsync(batch, ct).ConfigureAwait(false);
        await store.WriteAsync(review, ct).ConfigureAwait(false);
        return review;
    }

    /// <summary>Consumes one current review and captures its precise actions for queued execution.</summary>
    public async Task<CleanupBatch> QueueExecutionAsync(string id, string reviewId, string actor, CancellationToken ct)
    {
        using var lease = await gate.EnterAsync(ct).ConfigureAwait(false);
        var batch = await cleanup.RequiredAsync(id, ct).ConfigureAwait(false);
        RequireReady(batch);
        var review = await store.ReadAsync<CleanupExecutionReview>(reviewId, ct).ConfigureAwait(false);
        if (review is null || review.ConsumedAt is not null || review.BatchId != id || review.BatchRevision != batch.Revision || review.ExpiresAt <= clock.GetUtcNow())
        {
            throw new ReportingException("This final review expired. Review the current plan again.", 409);
        }
        var current = await BuildReviewAsync(batch, ct).ConfigureAwait(false);
        if (review.Stamp != current.Stamp)
        {
            throw new ReportingException("The titles, checks or configured operations changed. Refresh the final review.", 409);
        }
        if (!review.Items.Any(item => item.Eligible))
        {
            throw new ReportingException("No titles currently qualify for deletion. Review the reasons or cancel this plan.", 409);
        }
        using var claim = await coordinator.EnterAsync(id, ct).ConfigureAwait(false);
        await cleanup.ThrowIfCancelledAsync(batch, ct).ConfigureAwait(false);
        batch.ExecutionReviewId = review.Id;
        batch.ExecutionConfirmedAt = clock.GetUtcNow();
        batch.ExecutionConfirmedBy = actor;
        batch.Status = BatchStatus.Queued;
        foreach (var target in batch.Targets)
        {
            target.ExecutionIncluded = review.Items.Single(item => item.ItemKey == target.ItemKey).Eligible;
            target.Actions = [.. review.Items.Single(item => item.ItemKey == target.ItemKey).Actions.Select(action => action with { })];
        }
        review.ConsumedAt = clock.GetUtcNow();
        await store.CommitAsync([ModelJson.Change(batch), ModelJson.Change(review), ModelJson.Change(new AuditEntry
        {
            At = clock.GetUtcNow(), Actor = actor, Action = "batch.execution.confirmed", Detail = id
        })], ct).ConfigureAwait(false);
        return batch;
    }

    /// <summary>Abandons authorization when the bounded execution queue cannot accept the request.</summary>
    public async Task ReleaseQueuedAsync(string id, CancellationToken ct)
    {
        using var lease = await gate.EnterAsync(ct).ConfigureAwait(false);
        var batch = await cleanup.RequiredAsync(id, ct).ConfigureAwait(false);
        if (batch.Status == BatchStatus.Queued)
        {
            batch.Status = BatchStatus.Ready;
            batch.ExecutionReviewId = null;
            batch.ExecutionConfirmedAt = null;
            batch.ExecutionConfirmedBy = null;
            foreach (var target in batch.Targets)
            {
                target.Actions = [];
                target.ExecutionIncluded = false;
            }
            batch.WorkflowMessage = "The operation queue was full. Review and confirm again when it is available.";
            await store.WriteAsync(batch, ct).ConfigureAwait(false);
        }
    }

    private void RequireReady(CleanupBatch batch)
    {
        if (batch.Status != BatchStatus.Ready || batch.NoticesCompletedAt is null || batch.DeleteAfter is null || batch.DeleteAfter > clock.GetUtcNow())
        {
            throw new ReportingException("Complete notices and the waiting period before the final review.", 409);
        }
    }

    private async Task<CleanupExecutionReview> BuildReviewAsync(CleanupBatch batch, CancellationToken ct)
    {
        await NoticeRecipientSafety.EnsureAsync(store, batch, ct, clock.GetUtcNow()).ConfigureAwait(false);
        var preview = await cleanup.PreviewSelectionsAsync(batch.Policy, batch.Targets.Select(target => target.ItemKey).ToArray(), ct, batch.Id).ConfigureAwait(false);
        var snapshot = await catalog.ReadAsync(ct).ConfigureAwait(false);
        var items = new List<CleanupReviewItem>();
        foreach (var target in batch.Targets)
        {
            var candidate = preview.FirstOrDefault(candidate => candidate.Metrics.Item.Key == target.ItemKey);
            var reasons = candidate?.Reasons.ToList() ?? ["Title is no longer available."];
            if (candidate is not null && candidate.Metrics.Item.Fingerprint != target.Fingerprint)
            {
                reasons.Add("The title or its files changed after this plan was created. Create a new draft.");
            }
            var actions = candidate is null ? [] : await cleanup.ActionsAsync(candidate.Metrics.Item, snapshot, reasons, ct).ConfigureAwait(false);
            items.Add(new CleanupReviewItem
            {
                ItemKey = target.ItemKey,
                Title = target.Title,
                Kind = candidate?.Metrics.Item.Kind ?? MediaKind.Movie,
                ScopeKind = target.ScopeKind,
                EpisodeLabels = target.EpisodeLabels,
                FileCount = candidate?.Metrics.Item.AssetKeys.Length ?? 0,
                EstimatedBytes = candidate?.Metrics.Item.EstimatedBytes,
                Fingerprint = candidate?.Metrics.Item.Fingerprint,
                Eligible = candidate is not null && candidate.Eligible && reasons.Count == 0,
                Reasons = [.. reasons.Distinct()],
                Actions = actions
            });
        }
        return new CleanupExecutionReview
        {
            BatchId = batch.Id,
            BatchRevision = batch.Revision,
            CreatedAt = clock.GetUtcNow(),
            ExpiresAt = clock.GetUtcNow().AddMinutes(15),
            Items = [.. items],
            Stamp = CleanupActions.Hash(items.Select(item => new { item.ItemKey, item.Fingerprint, item.Eligible, item.Reasons, Actions = CleanupActions.Stamp(item.Actions) }))
        };
    }
}
