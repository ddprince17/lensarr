namespace DavidHome.Lensarr.Models;

/// <summary>Frozen evidence about this recipient's request, without implying an episode-specific request.</summary>
public enum RequestRelationship
{
    /// <summary>Request matching was unavailable or its precise detail was not captured.</summary>
    Unknown,
    /// <summary>A movie request directly matches this movie's typed provider identity.</summary>
    DirectMovie,
    /// <summary>A related series request exists, but its season scope is not recorded.</summary>
    RelatedSeries,
    /// <summary>A related season request exists; individual episodes are not inferred to have been requested.</summary>
    RelatedSeason,
    /// <summary>No request matches this planned scope for the linked recipient.</summary>
    NoMatchingRequest
}
