namespace DavidHome.Lensarr.Models;

/// <summary>A reviewed deletion plan with captured recipients, notice duration and item fingerprints.</summary>
public record CleanupBatch : Entity
{
    /// <summary>The display name shown to the administrator or recipient.</summary>
    public string Name { get; set; } = "";
    /// <summary>The administrator criteria captured when this cleanup draft was created.</summary>
    public CleanupPolicy Policy { get; set; } = new();
    /// <summary>The exact captured title inventories and individually persisted outcomes.</summary>
    public List<CleanupTarget> Targets { get; set; } = [];
    /// <summary>The persisted workflow or provider-request state.</summary>
    public BatchStatus Status { get; set; }
    /// <summary>The timestamp when this document or plan was created.</summary>
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>The account name that created the plan or exception.</summary>
    public string CreatedBy { get; set; } = "";
    /// <summary>The timestamp when the notice stage was prepared.</summary>
    public DateTimeOffset? NoticesStartedAt { get; set; }
    /// <summary>The account name that prepared the notice stage.</summary>
    public string? NoticesStartedBy { get; set; }
    /// <summary>The earliest permissible removal time after the captured notice period.</summary>
    public DateTimeOffset? DeleteAfter { get; set; }
    /// <summary>When every captured recipient was informed or an administrator confirmed external notices.</summary>
    public DateTimeOffset? NoticesCompletedAt { get; set; }
    /// <summary>The required notice duration in days, captured when notices are prepared for a plan.</summary>
    public int NoticeDays { get; set; }
    /// <summary>The reviewed recipient identifiers captured when notices were prepared.</summary>
    public string[] NoticeRecipientIds { get; set; } = [];
    /// <summary>Explicit unattempted no-send decisions for this revision; captured recipient history is never removed.</summary>
    public NoticeRecipientExclusion[] NoticeExclusions { get; set; } = [];
    /// <summary>The captured notice-plan revision used to scope idempotent recipient deliveries.</summary>
    public int Revision { get; set; }
    /// <summary>Whether this plan requires recipient notices before its wait can begin.</summary>
    public bool RequireNotices { get; set; } = true;
    /// <summary>An optional administrator email for the ready-for-review notification.</summary>
    public string ReadyEmail { get; set; } = "";
    /// <summary>Whether the administrator explicitly requested the optional readiness email.</summary>
    public bool NotifyByEmail { get; set; }
    /// <summary>When expiry was durably recorded as ready for administrator review.</summary>
    public DateTimeOffset? ReadyAt { get; set; }
    /// <summary>The final reviewed action snapshot that authorized this one execution.</summary>
    public string? ExecutionReviewId { get; set; }
    /// <summary>When the administrator confirmed the final destructive action review.</summary>
    public DateTimeOffset? ExecutionConfirmedAt { get; set; }
    /// <summary>The administrator who confirmed the final destructive action review.</summary>
    public string? ExecutionConfirmedBy { get; set; }
    /// <summary>The durable request time after which no new side-effect claim may start.</summary>
    public DateTimeOffset? CancellationRequestedAt { get; set; }
    /// <summary>When this plan entered History, with all individual outcomes retained.</summary>
    public DateTimeOffset? FinishedAt { get; set; }
    /// <summary>Guidance about recovery or interruption, without raw provider diagnostics.</summary>
    public string? WorkflowMessage { get; set; }
    /// <summary>The administrator who accepted cancellation, populated by the plan listing.</summary>
    public string? CancelledBy { get; set; }
    /// <summary>Query-populated accepted removal-notice count for this revision.</summary>
    public int NoticeAccepted { get; set; }
    /// <summary>Query-populated explicit no-send count, separate from SMTP acceptance.</summary>
    public int NoticeExcluded { get; set; }
    /// <summary>Query-populated queued or currently sending removal-notice count.</summary>
    public int NoticePending { get; set; }
    /// <summary>Query-populated notice failures requiring correction before retry.</summary>
    public int NoticeFailed { get; set; }
    /// <summary>Query-populated uncertain notices requiring independent verification.</summary>
    public int NoticeUncertain { get; set; }
    /// <summary>Query-populated optional readiness email state.</summary>
    public string? ReadyEmailStatus { get; set; }
    /// <summary>Query-populated optional readiness email recovery instructions.</summary>
    public string? ReadyEmailError { get; set; }
}
