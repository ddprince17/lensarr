namespace DavidHome.Lensarr.Models;

/// <summary>A lightweight TV catalog row whose display facts never certify a destructive selection.</summary>
public sealed record TvBrowseNode
{
    /// <summary>Structured captured-policy facts, independent of finite action proof.</summary>
    public CleanupEligibility Eligibility { get; init; } = new();
    /// <summary>The stable scope key, or a source-qualified key for unknown coordinates.</summary>
    public string Key { get; init; } = "";
    /// <summary>Whether the row describes a season or an episode.</summary>
    public CleanupScopeKind Kind { get; init; }
    /// <summary>The canonical parent series and its bounded metadata.</summary>
    public TitleMetrics Root { get; init; } = new();
    /// <summary>Scoped metadata and reporting-period activity without file or membership arrays.</summary>
    public TitleMetrics Metrics { get; init; } = new();
    /// <summary>The complete distinct episode count within the current metadata scope.</summary>
    public int EpisodeCount { get; init; }
    /// <summary>The complete number of provider-scoped episode copies.</summary>
    public int SourceCount { get; init; }
    /// <summary>Whether every source has known season and episode coordinates.</summary>
    public bool NumberingKnown { get; init; }
    /// <summary>Whether this row can request finite selection review; eligibility still requires that review.</summary>
    public bool CanReview { get; init; }
    /// <summary>A compact numbering-unavailable or selection-limit explanation, or null when review is supported.</summary>
    public string? CanReviewReason { get; init; }
}
