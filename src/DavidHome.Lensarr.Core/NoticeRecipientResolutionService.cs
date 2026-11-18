using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Serializes explicit recipient resolution with account and plan changes; SQLite rechecks cross-process races.</summary>
public sealed class NoticeRecipientResolutionService(INoticeRecipientResolutions resolutions, OperationGate gate, CleanupCoordinator coordinator)
{
    /// <summary>Reads a current review without mutating mail, recipient lists or waiting periods.</summary>
    public Task<NoticeHeldRecipientReview> ReviewAsync(string batchId, string personId, CancellationToken ct) => resolutions.ReviewAsync(batchId, personId, ct);

    /// <summary>Confirms current facts explicitly; an independent subsequent Send action is required.</summary>
    public async Task<NoticeRecipientStatus> ApproveAsync(string batchId, string personId, int revision, string fingerprint, string actor, CancellationToken ct)
    {
        using var lease = await gate.EnterAccountChangeAsync(ct).ConfigureAwait(false);
        using var claim = await coordinator.EnterAsync(batchId, ct).ConfigureAwait(false);
        return await resolutions.ApproveAsync(batchId, personId, revision, fingerprint, actor, ct).ConfigureAwait(false);
    }

    /// <summary>Records No Send only after explicit required-reason confirmation and fresh never-attempted proof.</summary>
    public async Task<NoticeRecipientStatus> ExcludeAsync(string batchId, string personId, int revision, string fingerprint, string reason, string actor, CancellationToken ct)
    {
        using var lease = await gate.EnterAccountChangeAsync(ct).ConfigureAwait(false);
        using var claim = await coordinator.EnterAsync(batchId, ct).ConfigureAwait(false);
        return await resolutions.ExcludeAsync(batchId, personId, revision, fingerprint, reason, actor, ct).ConfigureAwait(false);
    }
}
