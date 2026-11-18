using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Builds body-free held obligations; it never grants authority or fabricates delivery history.</summary>
public static class NoticePreparationHolds
{
    /// <summary>Captures only the safe reason and original recipient binding, without a rendered envelope or capability.</summary>
    public static ReportDelivery Create(CleanupBatch batch, string personId, NoticeRecipientStatus status, DateTimeOffset at,
        ReportDelivery? previous = null) => new()
        {
            Id = Identity.For(batch.Id, batch.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture), personId),
            BatchId = batch.Id,
            BatchRevision = batch.Revision,
            PersonId = personId,
            RecipientName = status.Name,
            CreatedAt = previous?.CreatedAt ?? at,
            Status = DeliveryStatus.ReviewRequired,
            SmtpAttemptCount = 0,
            PreparationReason = status.Reason,
            PreparationReviewRequired = status.RequiresReview,
            Error = "Not queued: " + status.Reason + ". Review this captured recipient; no message or private link was issued."
        };
}
