namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>A reviewed deletion plan with captured recipients, notice duration and item fingerprints.</summary>
public record CleanupBatch : Entity
{
    /// <summary>The display name shown to the administrator or recipient.</summary>
    public string Name { get; set; } = "";
    /// <summary>The administrator criteria captured when this cleanup draft was created.</summary>
    public CleanupPolicy Policy { get; set; } = new();
    /// <summary>The exact approved title inventories and individually persisted outcomes.</summary>
    public List<CleanupTarget> Targets { get; set; } = [];
    /// <summary>The persisted workflow or provider-request state.</summary>
    public BatchStatus Status { get; set; }
    /// <summary>The timestamp when this document or plan was created.</summary>
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>The account name that created the plan or exception.</summary>
    public string CreatedBy { get; set; } = "";
    /// <summary>The timestamp when the captured plan was approved.</summary>
    public DateTimeOffset? ApprovedAt { get; set; }
    /// <summary>The account name that approved the captured plan.</summary>
    public string? ApprovedBy { get; set; }
    /// <summary>The earliest permissible removal time after the captured notice period.</summary>
    public DateTimeOffset? DeleteAfter { get; set; }
    /// <summary>When every captured recipient was informed or an administrator confirmed external notices.</summary>
    public DateTimeOffset? NoticesCompletedAt { get; set; }
    /// <summary>The required notice duration in days, captured at approval for a batch.</summary>
    public int NoticeDays { get; set; }
    /// <summary>The reviewed recipient identifiers captured when this plan was approved.</summary>
    public string[] NoticeRecipientIds { get; set; } = [];
    /// <summary>The approved plan revision used to scope idempotent recipient deliveries.</summary>
    public int Revision { get; set; }
}
