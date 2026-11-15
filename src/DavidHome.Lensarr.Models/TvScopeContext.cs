namespace DavidHome.Lensarr.Models;

/// <summary>One exact ancestor used for navigation, never an inferred selection or child metric.</summary>
public sealed record TvScopeContext
{
    /// <summary>The server-issued canonical root or scope key.</summary>
    public string Key { get; init; } = "";
    /// <summary>The canonical movie or series root owning this exact context.</summary>
    public string RootKey { get; init; } = "";
    /// <summary>Movie, series, season or episode.</summary>
    public string Kind { get; init; } = "";
    /// <summary>The ancestor's display label.</summary>
    public string Title { get; init; } = "";
    /// <summary>Cached artwork for this exact navigation context.</summary>
    public TvArtwork Artwork { get; init; } = new();
    /// <summary>The known season, including Specials zero.</summary>
    public int? SeasonNumber { get; init; }
    /// <summary>The known episode number.</summary>
    public int? EpisodeNumber { get; init; }
}
