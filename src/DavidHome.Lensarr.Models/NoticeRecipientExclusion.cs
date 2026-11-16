namespace DavidHome.Lensarr.Models;

/// <summary>An explicit no-send decision retained alongside the unchanged captured recipient list.</summary>
/// <param name="PersonId">The exact captured canonical profile.</param>
/// <param name="Reason">The reviewed non-delivery reason.</param>
/// <param name="Revision">The captured notice revision to which this decision belongs.</param>
/// <param name="DeliveryId">The corresponding never-attempted excluded outbox record.</param>
/// <param name="At">The time the administrator requested this exclusion through Send notices.</param>
public sealed record NoticeRecipientExclusion(string PersonId, NoticeExclusionReason Reason, int Revision, string DeliveryId, DateTimeOffset At);
