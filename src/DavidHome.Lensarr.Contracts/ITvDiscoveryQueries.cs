using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Contracts;

/// <summary>One indexed catalog search across roots, seasons and episodes without fuzzy identity joins.</summary>
public interface ITvDiscoveryQueries
{
    /// <summary>Applies parsed search, view, captured policy and visible filters before global cursor paging.</summary>
    /// <param name="view">Grouped, movies, series, seasons or episodes.</param>
    /// <param name="request">The raw query, kind, sort, period and bounded page controls.</param>
    /// <param name="policy">Captured cleanup criteria, or null for policy-free library discovery.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>Direct hits with exact identities, bounded paths and their own scope facts.</returns>
    Task<TvDiscoveryPage> ReadAsync(string view, ListingRequest request, CleanupPolicy? policy, CancellationToken ct);
}
