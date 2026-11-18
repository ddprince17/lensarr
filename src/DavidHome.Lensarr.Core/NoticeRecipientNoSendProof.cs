using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Validates an explicit audited no-notification obligation; it grants no personal, SMTP or cleanup authority.</summary>
public static class NoticeRecipientNoSendProof
{
    /// <summary>Checks only the canonical administrator decision bound to the unchanged captured recipient and frozen selection.</summary>
    public static bool ValidLedger(CleanupBatch batch, NoticeRecipientExclusion entry, string? selectionHash = null) =>
        entry.Reason == NoticeExclusionReason.AdministratorDecision && entry.Revision == batch.Revision &&
        batch.NoticeRecipientIds.Contains(entry.PersonId) && entry.At >= batch.NoticesStartedAt &&
        entry.DeliveryId == Identity.For(batch.Id, batch.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture), entry.PersonId) &&
        !string.IsNullOrWhiteSpace(entry.Actor) && entry.ReviewReason?.Trim().Length is >= 3 and <= 1000 &&
        entry.ReviewFingerprint is { Length: 64 } && entry.ReviewFingerprint.All(Uri.IsHexDigit) &&
        NoticeTokens.Equal(entry.FrozenSelectionHash ?? "", selectionHash ?? NoticeRecipientAcknowledgementBinding.Scope(batch, []));

    /// <summary>Requires its exact body-free, capability-free zero-attempt excluded record; excluded is never SMTP accepted.</summary>
    public static bool MatchesDelivery(CleanupBatch batch, NoticeRecipientExclusion entry, ReportDelivery delivery) =>
        delivery.Id == entry.DeliveryId && delivery.BatchId == batch.Id && delivery.BatchRevision == batch.Revision && delivery.PersonId == entry.PersonId &&
        delivery.Status == DeliveryStatus.Excluded && delivery.ExclusionReason == NoticeExclusionReason.AdministratorDecision && delivery.ExcludedAt == entry.At &&
        delivery.SmtpAttemptCount == 0 && delivery.SmtpAttemptedAt is null && delivery.SmtpClaimId is null && delivery.SentAt is null &&
        delivery.NextAttemptAt is null && delivery.PublicNoticeGrantId is null && delivery.NoticeContentCiphertext.Length == 0 &&
        delivery.Html.Length == 0 && delivery.Subject.Length == 0 && delivery.Recipient.Length == 0;
}
