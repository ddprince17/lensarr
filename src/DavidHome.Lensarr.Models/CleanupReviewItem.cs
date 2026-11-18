namespace DavidHome.Lensarr.Models;

/// <summary>The current checks and exact configured actions for a captured plan title.</summary>
public sealed record CleanupReviewItem
{
    /// <summary>The stable position inside this immutable review generation.</summary>
    public int Position { get; init; }
    /// <summary>The complete operation count, independently of its child page.</summary>
    public int ActionCount { get; init; }
    /// <summary>The complete frozen label count, independently of its child page.</summary>
    public int EpisodeCount { get; init; }
    /// <summary>The title identity captured by the draft.</summary>
    public string ItemKey { get; init; } = "";
    /// <summary>The title displayed in the plan and final review.</summary>
    public string Title { get; init; } = "";
    /// <summary>The whole-title, certified season or individual episode scope.</summary>
    public CleanupScopeKind ScopeKind { get; init; }
    /// <summary>The exact frozen episode labels retained through final confirmation.</summary>
    public string[] EpisodeLabels { get; init; } = [];
    /// <summary>Whether current evidence permits a deletion attempt.</summary>
    public bool Eligible { get; init; }
    /// <summary>All current reasons that prevent this title from being changed.</summary>
    public string[] Reasons { get; init; } = [];
    /// <summary>The currently observed inventory fingerprint.</summary>
    public string? Fingerprint { get; init; }
    /// <summary>The concrete operations, including associated manager unmonitoring.</summary>
    public CleanupAction[] Actions { get; init; } = [];
    /// <summary>Movie or whole-series scope for the final administrator decision.</summary>
    public MediaKind Kind { get; init; }
    /// <summary>Verified unique physical file count, with shared files counted once.</summary>
    public int FileCount { get; init; }
    /// <summary>Estimated unique physical bytes for this title.</summary>
    public long? EstimatedBytes { get; init; }
}
