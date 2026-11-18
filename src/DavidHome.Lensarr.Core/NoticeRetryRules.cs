using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Conservative failed-only retry policy, shared by status presentation and transactional queue preparation.</summary>
public static class NoticeRetryRules
{
    /// <summary>Explains why this exact current delivery cannot safely be offered as a failed-only retry.</summary>
    public static string? Blocker(ReportDelivery delivery, CleanupBatch? batch, DateTimeOffset now, bool? preparedMessageAvailable = null, DateTimeOffset? smtpAvailableAt = null)
    {
        if (delivery.Status != DeliveryStatus.Failed)
        {
            return delivery.Status == DeliveryStatus.Uncertain ? "acceptanceUncertain" : "notFailed";
        }
        if (batch is null || batch.NoticesStartedAt is null || batch.Status is not (BatchStatus.Notices or BatchStatus.Waiting) || batch.CancellationRequestedAt is not null ||
            batch.Revision != delivery.BatchRevision || !batch.NoticeRecipientIds.Contains(delivery.PersonId))
        {
            return "planChanged";
        }
        if (batch.Status == BatchStatus.Waiting && (batch.NoticesCompletedAt is null || batch.DeleteAfter is null ||
            batch.NoticeDays is < 0 or > 3650 || batch.NoticesCompletedAt > DateTimeOffset.MaxValue.AddDays(-batch.NoticeDays) ||
            batch.DeleteAfter != batch.NoticesCompletedAt.Value.AddDays(batch.NoticeDays)))
        {
            return "deadlineUnavailable";
        }
        if (batch.DeleteAfter <= now)
        {
            return "deadlineExpired";
        }
        if (batch.DeleteAfter is { } deadline && (delivery.NextAttemptAt >= deadline || smtpAvailableAt >= deadline))
        {
            return "retryWindowUnavailable";
        }
        if (!NoticeRetryPolicy.HasSafeAttemptHistory(delivery))
        {
            return "attemptHistoryUnknown";
        }
        if (delivery.SmtpAttemptCount == int.MaxValue)
        {
            return "attemptHistoryLimit";
        }
        if (!(preparedMessageAvailable ?? delivery.NoticeContentCiphertext.Length > 0) || delivery.NoticePreferenceFingerprint.Length == 0)
        {
            return "preparedMessageUnavailable";
        }
        return null;
    }

    /// <summary>Provides fixed actionable guidance without arbitrary SMTP response text.</summary>
    public static string Message(string blocker) => blocker switch
    {
        "acceptanceUncertain" => "SMTP acceptance is uncertain. Verify delivery separately; failed-only retry will not resend this notice.",
        "notFailed" => "Only failed notices can be queued by this action. Accepted, excluded, queued and sending notices are unchanged.",
        "planChanged" => "This notice no longer belongs to the current active Notices or Waiting revision. Review its plan history.",
        "deadlineUnavailable" => "The original waiting deadline cannot be verified. Review this plan; retry cannot create a new deadline.",
        "deadlineExpired" => "The original waiting deadline has elapsed. This action cannot extend it or resend its expired notice.",
        "retryWindowUnavailable" => "The required SMTP cooldown reaches the original waiting deadline. Retry cannot bypass that delay or extend the notice lifetime.",
        "attemptHistoryUnknown" => "Prior submission or acceptance evidence is incomplete. Verify delivery manually; this notice cannot be safely retried.",
        "attemptHistoryLimit" => "Lifetime SMTP attempt history has reached its storage bound. Review delivery history before any further submission.",
        "authorizationChanged" => "Current recipient identity, privacy or permission verification is unavailable. Review the captured recipient in People before retrying.",
        "capabilityUnavailable" => "The original private notice is revoked or unavailable. Retry cannot issue a replacement link; review the plan and delivery history.",
        "preparedMessageUnavailable" => "The original prepared message or privacy proof is unavailable. Review delivery history; retry cannot prepare a replacement message.",
        _ => "Current recipient authorization could not be verified. Review People and the captured plan before retrying."
    };
}
