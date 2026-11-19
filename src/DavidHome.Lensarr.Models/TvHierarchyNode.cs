namespace DavidHome.Lensarr.Models;

/// <summary>One bounded hierarchy group with exact, server-resolved finite membership.</summary>
public sealed record TvHierarchyNode
{
    /// <summary>The scope identity, never a browser-supplied provider address.</summary>
    public string Key { get; init; } = "";
    /// <summary>The season index; zero is Specials and null is unknown.</summary>
    public int? SeasonNumber { get; init; }
    /// <summary>The episode index, if this node represents one episode.</summary>
    public int? EpisodeNumber { get; init; }
    /// <summary>The complete distinct episode count, independent of the visible page.</summary>
    public int EpisodeCount { get; init; }
    /// <summary>Whether the complete finite membership has verified identity, without truncation.</summary>
    public bool Complete { get; init; }
    /// <summary>Exact current source identities for scoped history, without truncation.</summary>
    public string[] SourceItemIds { get; init; } = [];
    /// <summary>Complete episode keys for explicit season selection normalization, without truncation.</summary>
    public string[] EpisodeKeys { get; init; } = [];
    /// <summary>Opaque verified asset identities used only for unique selection totals.</summary>
    public string[] AssetKeys { get; init; } = [];
    /// <summary>Per-episode inventory digests for narrowing a certified parent without adding children.</summary>
    public Dictionary<string, string> EpisodeFingerprints { get; init; } = [];
    /// <summary>Per-episode asset identities for unique finite selection totals.</summary>
    public Dictionary<string, string[]> EpisodeAssets { get; init; } = [];
    /// <summary>Human-readable connection names for source-specific viewing facts.</summary>
    public Dictionary<string, string> SourceLabels { get; init; } = [];
    /// <summary>Leaf-based facts, policy eligibility and all blocking reasons.</summary>
    public CleanupCandidate Candidate { get; init; } = new(new TitleMetrics(), false, []);
}
