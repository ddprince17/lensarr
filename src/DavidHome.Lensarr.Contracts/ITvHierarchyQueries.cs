using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Contracts;

/// <summary>Bounded catalog hierarchy and complete finite membership reads, separate from person history.</summary>
public interface ITvHierarchyQueries
{
    /// <summary>Lists seasons or episodes with server search, stable cursors and leaf activity.</summary>
    /// <param name="titleKey">The canonical series identity.</param>
    /// <param name="season">The selected season, with null representing the unknown group.</param>
    /// <param name="episodes">Whether to return episodes rather than seasons.</param>
    /// <param name="request">Search, period and bounded page controls.</param>
    /// <param name="policy">Optional cleanup criteria; null is a read-only viewing hierarchy.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>A page whose counts and complete membership do not depend on page size.</returns>
    Task<CursorPage<TvHierarchyNode>> ReadAsync(string titleKey, int? season, bool episodes, ListingRequest request, CleanupPolicy? policy, CancellationToken ct);

    /// <summary>Resolves a complete season or episode scope before querying person history.</summary>
    /// <param name="titleKey">The canonical series identity.</param>
    /// <param name="season">The selected season, including Specials zero.</param>
    /// <param name="episode">An optional exact episode coordinate within the validated series.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>A complete bounded set of actual source identities; ambiguous scopes are rejected.</returns>
    Task<string[]> MembershipAsync(string titleKey, int season, int? episode, CancellationToken ct);
}
