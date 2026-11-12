namespace DavidHome.Lensarr.Models;

/// <summary>One scoped overview; lazy sections are queried independently using the same identity.</summary>
public sealed record TvScopeOverview
{
    /// <summary>The exact requested scope and its display metadata.</summary>
    public TvScopeContext Scope { get; init; } = new();
    /// <summary>Actual all-member scope metrics, never ancestor fallback data.</summary>
    public TitleMetrics Item { get; init; } = new();
    /// <summary>At most two navigation ancestors.</summary>
    public TvScopeContext[] Parents { get; init; } = [];
    /// <summary>Safe scoped artwork candidates.</summary>
    public TvArtwork Artwork { get; init; } = new();
    /// <summary>Explicit supported read and action sections.</summary>
    public TvScopeCapabilities Capabilities { get; init; } = new();
}
