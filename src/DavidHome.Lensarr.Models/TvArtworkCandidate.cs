namespace DavidHome.Lensarr.Models;

/// <summary>One bounded authorized image candidate with retained provider provenance.</summary>
public sealed record TvArtworkCandidate
{
    /// <summary>The safe local proxy/cache URL; no provider location is exposed.</summary>
    public string Url { get; init; } = "";
    /// <summary>The opaque authorized cache key.</summary>
    public string Key { get; init; } = "";
    /// <summary>The exact series/season/episode that supplied this reference.</summary>
    public string OriginScopeKey { get; init; } = "";
    /// <summary>Series, season or episode image provenance.</summary>
    public string Kind { get; init; } = "";
    /// <summary>Whether the reference comes from an ancestor rather than the requested scope.</summary>
    public bool IsInherited { get; init; }
    /// <summary>The opaque provider-scoped asset identity used for distinctness without runtime image comparison.</summary>
    public string AssetIdentity { get; init; } = "";
}
