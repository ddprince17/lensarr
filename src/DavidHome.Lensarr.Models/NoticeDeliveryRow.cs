namespace DavidHome.Lensarr.Models;

/// <summary>Administrator-only compact SMTP acceptance metadata, without message bodies, capability hashes or write proofs.</summary>
public sealed record NoticeDeliveryRow
{
    /// <summary>The immutable captured delivery key.</summary>
    public string Id { get; init; } = "";
    /// <summary>The captured cleanup plan key.</summary>
    public string BatchId { get; init; } = "";
    /// <summary>The captured notice revision.</summary>
    public int BatchRevision { get; init; }
    /// <summary>The current unmerged display name or safe captured historical fallback.</summary>
    public string RecipientName { get; init; } = "";
    /// <summary>The captured destination address; empty means no email address.</summary>
    public string Recipient { get; init; } = "";
    /// <summary>The durable SMTP outcome, distinct from inbox delivery.</summary>
    public DeliveryStatus Status { get; init; }
    /// <summary>When this delivery was prepared.</summary>
    public DateTimeOffset CreatedAt { get; init; }
    /// <summary>When SMTP confirmed acceptance, if known.</summary>
    public DateTimeOffset? SentAt { get; init; }
    /// <summary>Fixed sanitized guidance without raw SMTP response text.</summary>
    public string? Error { get; init; }
    /// <summary>The explicit no-send reason, separate from acceptance.</summary>
    public NoticeExclusionReason ExclusionReason { get; init; }
    /// <summary>When the explicit exclusion was recorded.</summary>
    public DateTimeOffset? ExcludedAt { get; init; }
    /// <summary>Durable submission attempts; null means unknown history.</summary>
    public int? SmtpAttemptCount { get; init; }
    /// <summary>Attempts used within the current explicit automatic cycle, or null for inconsistent history.</summary>
    public int? AutomaticAttemptCount { get; init; }
    /// <summary>The configured per-cycle automatic attempt limit; explicit safe failed retry may start a new cycle.</summary>
    public int AutomaticAttemptLimit { get; init; }
    /// <summary>The next eligible scheduled attempt, without changing the notice deadline.</summary>
    public DateTimeOffset? NextAttemptAt { get; init; }
    /// <summary>The fixed numeric negative SMTP response, if known.</summary>
    public int? SmtpStatusCode { get; init; }
    /// <summary>The structured safe SMTP failure category.</summary>
    public SmtpFailureReason? SmtpFailureReason { get; init; }
    /// <summary>Whether current compact metadata permits offering retry; the command revalidates physical proof.</summary>
    public bool CanRetry { get; init; }
    /// <summary>The stable failed-only retry blocker, if any.</summary>
    public string? RetryBlocker { get; init; }
    /// <summary>Actionable fixed guidance for a blocked retry.</summary>
    public string? RetryMessage { get; init; }
}
