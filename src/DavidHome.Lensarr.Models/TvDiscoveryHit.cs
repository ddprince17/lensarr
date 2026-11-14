namespace DavidHome.Lensarr.Models;

/// <summary>One direct catalog match with bounded ancestor context and exact-scope facts.</summary>
public sealed record TvDiscoveryHit
{
    /// <summary>The unchanged canonical root or server-issued child scope identity.</summary>
    public string Key { get; init; } = "";
    /// <summary>Movie, series, season or episode.</summary>
    public string Kind { get; init; } = "";
    /// <summary>The canonical movie or series root.</summary>
    public string RootKey { get; init; } = "";
    /// <summary>The known season; zero means Specials and null means unknown.</summary>
    public int? SeasonNumber { get; init; }
    /// <summary>The known episode number.</summary>
    public int? EpisodeNumber { get; init; }
    /// <summary>The short grouped label.</summary>
    public string Title { get; init; } = "";
    /// <summary>The series-prefixed flat label, preserving natural season/episode coordinates.</summary>
    public string DisplayTitle { get; init; } = "";
    /// <summary>Root summary for navigation only; never substitute these metrics for Item.</summary>
    public TitleMetrics Root { get; init; } = new();
    /// <summary>The actual matched scope's metrics.</summary>
    public TitleMetrics Item { get; init; } = new();
    /// <summary>At most two exact ancestors; these are context rather than additional matches.</summary>
    public TvScopeContext[] Path { get; init; } = [];
    /// <summary>Authorized artwork fallback and distinctness.</summary>
    public TvArtwork Artwork { get; init; } = new();
    /// <summary>Own and inherited policy facts; all values remain unevaluated for policy-free browsing.</summary>
    public CleanupEligibility Eligibility { get; init; } = new();
    /// <summary>Whether finite action review is structurally possible, independent of its eventual authorization.</summary>
    public bool CanReview { get; init; }
    /// <summary>Frozen, server-prepared selection proof; absent outside administrator cleanup browsing.</summary>
    public TvHierarchyNode? PreparedSelection { get; init; }
    /// <summary>A structured numbering/selection-limit reason independent of policy failure.</summary>
    public string? CanReviewReason { get; init; }
    /// <summary>The complete logical episode count, not capped to finite action limits.</summary>
    public int EpisodeCount { get; init; }
    /// <summary>The complete current source-copy count.</summary>
    public int SourceCount { get; init; }
}
