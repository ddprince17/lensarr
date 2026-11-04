using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Contracts;

/// <summary>Bounded playback reads for an explicitly resolved set of catalog source identities.</summary>
public interface IPlaybackScopeQueries
{
    /// <summary>Filters selected person playback to exact sources before cursor paging; callers authorize the person and resolve complete membership.</summary>
    /// <param name="personId">The authorized canonical person identifier.</param>
    /// <param name="request">The required canonical title key, optional intersecting filters, page size and cursor.</param>
    /// <param name="sourceItemIds">A nonempty set of at most 200 exact source identifiers belonging to the requested title.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller.</param>
    /// <returns>One playback page; invalid or unresolved membership is rejected rather than widened.</returns>
    Task<CursorPage<PersonWatchActivity>> ActivityForSourcesAsync(string personId, ListingRequest request, string[] sourceItemIds,
        CancellationToken cancellationToken = default);
}
