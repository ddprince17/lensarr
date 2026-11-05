namespace DavidHome.Lensarr.Models;

/// <summary>A bounded own-to-ancestor fallback chain, separate from media identity and metrics.</summary>
public sealed record TvArtwork
{
    /// <summary>At most six ordered, deduplicated safe image references.</summary>
    public TvArtworkCandidate[] Candidates { get; init; } = [];
    /// <summary>Whether retained provenance establishes an own image distinct from series artwork.</summary>
    public bool HasDistinctOwn { get; init; }
}
