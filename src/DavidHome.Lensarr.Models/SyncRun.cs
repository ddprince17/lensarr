namespace DavidHome.Lensarr.Models;

/// <summary>A retained, credential-free import diagnostic record for a single connection.</summary>
public sealed record SyncRun : Entity
{
    /// <summary>The batch that queued this attempt.</summary>
    public string BatchId { get; set; } = "";
    /// <summary>The stable configured connection identifier.</summary>
    public string ConnectionId { get; set; } = "";
    /// <summary>The connection's display name at the time of the import.</summary>
    public string ConnectionName { get; set; } = "";
    /// <summary>The provider being imported.</summary>
    public ProviderKind Kind { get; set; }
    /// <summary>The manual, scheduled or cleanup trigger.</summary>
    public string Trigger { get; set; } = "scheduled";
    /// <summary>For Plex imports, whether all retained history or an incremental overlap was requested; null for older or other-provider runs.</summary>
    public string? HistoryScope { get; set; }
    /// <summary>The requested Plex incremental history floor; null for an unrestricted history request.</summary>
    public DateTimeOffset? HistorySince { get; set; }
    /// <summary>The administrator or scheduler that requested the import.</summary>
    public string RequestedBy { get; set; } = "scheduler";
    /// <summary>When this connection was queued, in UTC.</summary>
    public DateTimeOffset QueuedAt { get; set; }
    /// <summary>When work on this connection started.</summary>
    public DateTimeOffset? StartedAt { get; set; }
    /// <summary>When the attempt completed or was interrupted.</summary>
    public DateTimeOffset? FinishedAt { get; set; }
    /// <summary>Whether the provider snapshot and its indexes were durably committed, independent of batch reconciliation.</summary>
    public bool SourceCommitted { get; set; }
    /// <summary>Whether final batch reconciliation completed; null when no batch readiness was recorded.</summary>
    public bool? ReportingReady { get; set; }
    /// <summary>When final batch reconciliation or interruption was recorded.</summary>
    public DateTimeOffset? BatchFinishedAt { get; set; }
    /// <summary>Monotonic connection duration through the durable snapshot commit, in milliseconds.</summary>
    public double? ElapsedMilliseconds { get; set; }
    /// <summary>Monotonic full batch duration including final reconciliation, in milliseconds.</summary>
    public double? BatchElapsedMilliseconds { get; set; }
    /// <summary>The current or final attempt outcome.</summary>
    public SyncRunStatus Status { get; set; }
    /// <summary>The current or last completed stage.</summary>
    public SyncRunStage Stage { get; set; }
    /// <summary>Counts from the committed snapshot; zero until a successful commit.</summary>
    public SyncImportCounts Counts { get; set; } = new();
    /// <summary>At most 100 processed movie or series previews, without file paths.</summary>
    public SyncedTitle[] Titles { get; set; } = [];
    /// <summary>At most 100 distinct people represented by imported accounts.</summary>
    public SyncedPerson[] People { get; set; } = [];
    /// <summary>Provider capability and completeness warnings.</summary>
    public string[] Warnings { get; set; } = [];
    /// <summary>A stable failure category suitable for remediation guidance.</summary>
    public string? ErrorCode { get; set; }
    /// <summary>A credential-safe failure description, never a raw upstream exception or response.</summary>
    public string? Error { get; set; }
    /// <summary>Bounded, credential-redacted exception evidence for administrators; null for older attempts.</summary>
    public string? TechnicalDetails { get; set; }
    /// <summary>Concrete suggestions appropriate to a known failure category.</summary>
    public string[] Remediation { get; set; } = [];
}
