using System.Text.Json.Serialization;

namespace DavidHome.Lensarr.Models;

/// <summary>A persistent recipient notice with an SMTP acceptance or uncertain outcome.</summary>
public record ReportDelivery : Entity
{
    /// <summary>An explicit new-recipient approval reference; null retains all original capture rules without fallback.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RecipientAcknowledgementId { get; init; }
    /// <summary>The complete domain-separated frozen scope bound to that explicit approval.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RecipientAcknowledgementScope { get; init; }
    /// <summary>New-send-only binding to the exact current recipient scope; never used to replace an old acknowledgement reference.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CurrentNoticeScopeCapture? CurrentNoticeScopeCapture { get; init; }

    /// <summary>A safe reason for a body-free never-attempted preparation hold.</summary>
    public string? PreparationReason { get; set; }
    /// <summary>Whether the current held obligation needs explicit current-facts approval rather than another unsupported retry.</summary>
    public bool PreparationReviewRequired { get; set; }
    /// <summary>The reviewed display name retained when the recipient cannot currently be resolved.</summary>
    public string RecipientName { get; set; } = "";
    /// <summary>The earliest automatic retry or freshness recheck, always within the existing notice lifetime.</summary>
    public DateTimeOffset? NextAttemptAt { get; set; }
    /// <summary>The unique durable SMTP attempt claim; never authorizes resending an uncertain attempt.</summary>
    public string? SmtpClaimId { get; set; }
    /// <summary>The structured, safe negative SMTP response code, when available.</summary>
    public int? SmtpStatusCode { get; set; }
    /// <summary>The safe failure category used for administrator guidance.</summary>
    public SmtpFailureReason? SmtpFailureReason { get; set; }
    /// <summary>Frozen item permission alternatives for freshness checks before SMTP submission.</summary>
    public string[][] LibraryAccessRequirements { get; set; } = [];
    /// <summary>The stable cleanup plan identifier.</summary>
    public string BatchId { get; set; } = "";
    /// <summary>The canonical person identifier, resolved through reviewed merge links.</summary>
    public string PersonId { get; set; } = "";
    /// <summary>The reviewed delivery email address captured when the notice was queued.</summary>
    public string Recipient { get; set; } = "";
    /// <summary>The prepared recipient notice subject.</summary>
    public string Subject { get; set; } = "";
    /// <summary>Escaped recipient notice HTML, including only entitled planned content.</summary>
    public string Html { get; set; } = "";
    /// <summary>Plain-text alternative for transient operational messages; never persisted with recipient notices.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Always)]
    public string? PlainTextBody { get; init; }
    /// <summary>The protected HTML/text notice envelope, including any private bearer link.</summary>
    public string NoticeContentCiphertext { get; set; } = "";
    /// <summary>The recipient preferences captured before rendering; explicit retries cannot silently expand the notice.</summary>
    public string NoticePreferenceFingerprint { get; set; } = "";
    /// <summary>The optional issued capability hash; the bearer is only in protected mail content.</summary>
    public string? PublicNoticeGrantId { get; set; }
    /// <summary>The persisted workflow or provider-request state.</summary>
    public DeliveryStatus Status { get; set; }
    /// <summary>Durable SMTP claims; zero proves a newly prepared outbox has never been attempted, while null is unknown.</summary>
    public int? SmtpAttemptCount { get; set; }
    /// <summary>The lifetime attempt count at the start of this explicitly authorized automatic cycle; lifetime history is never reset.</summary>
    public int SmtpCycleStartAttemptCount { get; set; }
    /// <summary>The durable first SMTP claim, persisted before any provider action and never cleared on retry.</summary>
    public DateTimeOffset? SmtpAttemptedAt { get; set; }
    /// <summary>The explicit no-send reason, distinct from accepted delivery.</summary>
    public NoticeExclusionReason ExclusionReason { get; set; }
    /// <summary>The administrator-requested no-send decision time, never an SMTP acceptance time.</summary>
    public DateTimeOffset? ExcludedAt { get; set; }
    /// <summary>The timestamp when this document or plan was created.</summary>
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>When the SMTP server accepted this notice; this does not prove inbox delivery.</summary>
    public DateTimeOffset? SentAt { get; set; }
    /// <summary>The captured notice-plan revision represented by this persistent delivery.</summary>
    public int BatchRevision { get; set; }
    /// <summary>A user-safe failure description without credentials or provider response bodies.</summary>
    public string? Error { get; set; }
}
