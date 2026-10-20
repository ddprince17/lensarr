namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>Deduplicated title statistics with qualified sessions, native evidence and counters separated.</summary>
public record TitleMetrics
{
    /// <summary>The catalog title represented by these statistics.</summary>
    public CatalogTitle Item { get; init; } = new();
    /// <summary>Qualified session plays after source precedence and stable event deduplication.</summary>
    public int Plays { get; init; }
    /// <summary>Native records without active duration, displayed separately from qualified plays.</summary>
    public int NativeHistoryPlays { get; init; }
    /// <summary>Qualified measured sessions plus nonoverlapping native watch records; provider counters are excluded.</summary>
    public int RecordedPlays => Plays + NativeHistoryPlays;
    /// <summary>An all-time provider counter snapshot; null means no applicable counter evidence.</summary>
    public int? ProviderPlayCount { get; init; }
    /// <summary>Viewing hours, including explicitly enabled and separately identified runtime estimates.</summary>
    public double? WatchHours => WatchTime.Hours;
    /// <summary>Per-title duration provenance and the known and estimated portions; server-wide totals cannot be assigned to a title.</summary>
    public WatchTimeMetrics WatchTime { get; init; } = new();
    /// <summary>Distinct canonical people with known activity, independent of provider user totals.</summary>
    public int UniqueViewers { get; init; }
    /// <summary>Sessions with a supported completion percentage of at least ninety percent.</summary>
    public int Completions { get; init; }
    /// <summary>The latest available playback timestamp across applicable evidence.</summary>
    public DateTimeOffset? LastPlayedAt { get; init; }
    /// <summary>Canonical identifiers for people with applicable viewing evidence.</summary>
    public string[] ViewerIds { get; init; } = [];
    /// <summary>Active manual or metadata exceptions preventing cleanup.</summary>
    public string[] ProtectionReasons { get; set; } = [];
    /// <summary>Whether source health and administrator assertions confirm a year of history; informational rather than a cleanup requirement.</summary>
    public bool HistoryReliable { get; init; }
    /// <summary>Whether an unfinished resume position blocks cleanup.</summary>
    public bool HasResumePosition { get; init; }
}
