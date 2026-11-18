namespace DavidHome.Lensarr.Models;

/// <summary>Authoritative current capability bindings from one coherent database read.</summary>
/// <param name="Grant">The immutable queued grant.</param>
/// <param name="Person">The current recipient.</param>
/// <param name="Status">The current canonical plan phase.</param>
/// <param name="Revision">The current canonical revision.</param>
/// <param name="NoticesStartedAt">The current notice-stage generation.</param>
/// <param name="NoticesCompletedAt">When the actual captured wait began.</param>
/// <param name="DeleteAfter">The canonical captured waiting deadline.</param>
/// <param name="NoticeDays">The current plan's captured duration.</param>
/// <param name="RecipientCaptured">Whether this recipient remains in the captured plan.</param>
/// <param name="Cancelled">Whether cancellation has been requested.</param>
/// <param name="Revoked">Whether a previous invalidation permanently revoked this grant.</param>
/// <param name="Acknowledgement">Only the explicit approval referenced by a new grant; no fallback lookup.</param>
/// <param name="AcknowledgementRevoked">Durable approval revocation, independent of current field restoration.</param>
/// <param name="CapturedDeadline">The first established durable deadline for this grant.</param>
public sealed record PublicNoticeAccess(PublicNoticeGrant Grant, Person Person, BatchStatus Status, int Revision,
    DateTimeOffset? NoticesStartedAt, DateTimeOffset? NoticesCompletedAt, DateTimeOffset? DeleteAfter, int NoticeDays,
    bool RecipientCaptured, bool Cancelled, bool Revoked, DateTimeOffset? CapturedDeadline,
    NoticeRecipientAcknowledgement? Acknowledgement = null, bool AcknowledgementRevoked = true)
{
    /// <summary>The current captured selection only for a new explicit approval reference; never returned by the public page DTO.</summary>
    public CleanupBatch? AcknowledgedPlan { get; init; }
    /// <summary>Whether a later privacy or identity epoch permanently invalidated a new-send capture.</summary>
    public bool CurrentScopeCaptureRevoked { get; init; }
}
