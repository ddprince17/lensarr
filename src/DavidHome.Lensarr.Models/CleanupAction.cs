namespace DavidHome.Lensarr.Models;

/// <summary>One reviewed provider operation, with a persisted intent and honest outcome.</summary>
public sealed record CleanupAction
{
    /// <summary>The stable operation position inside its captured item.</summary>
    public int Position { get; init; }
    /// <summary>The full file count without embedding file pages.</summary>
    public int FileCount { get; init; }
    /// <summary>The full affected-source count without embedding membership arrays.</summary>
    public int AffectedSourceCount { get; init; }
    /// <summary>The exact manager episode count without embedding manager addresses.</summary>
    public int MonitoringEpisodeCount { get; init; }
    /// <summary>Delete or unmonitor.</summary>
    public string Kind { get; init; } = "";
    /// <summary>The exact configured connection receiving this operation.</summary>
    public string ConnectionId { get; init; } = "";
    /// <summary>The connection name shown during final review.</summary>
    public string ConnectionName { get; init; } = "";
    /// <summary>The adapter family receiving this operation.</summary>
    public ProviderKind Provider { get; init; }
    /// <summary>The source inventory owner supplied to the adapter.</summary>
    public string SourceItemId { get; init; } = "";
    /// <summary>Exact affected leaf identities; parent/sibling items are never implied.</summary>
    public string[] AffectedSourceItemIds { get; init; } = [];
    /// <summary>The complete reviewed files/versions addressed by this deletion operation.</summary>
    public MediaFile[] Files { get; init; } = [];
    /// <summary>The actual parent used only to resolve selective monitoring.</summary>
    public string? ParentSourceItemId { get; init; }
    /// <summary>Exact finite monitoring addresses; null preserves whole-title semantics.</summary>
    public EpisodeMonitoringPlan? EpisodeMonitoring { get; set; }
    /// <summary>A hash of the exact destination and relevant configuration, without exposing credentials.</summary>
    public string ConfigurationStamp { get; init; } = "";
    /// <summary>Pending, uncertain, succeeded or skipped.</summary>
    public string Status { get; set; } = "pending";
    /// <summary>When the provider operation was claimed before the network request.</summary>
    public DateTimeOffset? AttemptedAt { get; set; }
    /// <summary>The credential-safe outcome of this exact operation.</summary>
    public string? Result { get; set; }
}
