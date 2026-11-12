namespace DavidHome.Lensarr.Models;

/// <summary>Parsed discovery terms; these never establish media identity or history membership.</summary>
public sealed record TvSearchQuery
{
    /// <summary>Normalized order-independent title or episode words.</summary>
    public string[] Terms { get; init; } = [];
    /// <summary>A compact conjunction-free form for joined show names.</summary>
    public string Compact { get; init; } = "";
    /// <summary>The explicitly requested season, including Specials zero.</summary>
    public int? SeasonNumber { get; init; }
    /// <summary>The explicitly requested positive episode number.</summary>
    public int? EpisodeNumber { get; init; }
    /// <summary>Whether any title words remain after parsing the requested coordinates.</summary>
    public bool HasTerms => Terms.Length > 0;
}
