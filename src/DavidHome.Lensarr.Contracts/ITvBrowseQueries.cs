using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Contracts;

/// <summary>Indexed TV catalog pages and explicit finite-scope review, independent of provider operations.</summary>
public interface ITvBrowseQueries
{
    /// <summary>Reads one global or root-scoped page without eager descendant inventories or certification.</summary>
    /// <param name="view">Seasons or episodes.</param>
    /// <param name="season">An optional nonnegative season or unknown; null means all seasons.</param>
    /// <param name="request">Search, ordering, optional canonical root, period and bounded paging controls.</param>
    /// <param name="policy">Optional read-only cleanup and library scope.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>Lightweight visible rows, matching metadata count and revision-bound continuation.</returns>
    Task<TvBrowsePage> ReadAsync(string view, string? season, ListingRequest request, CleanupPolicy? policy, CancellationToken ct);

    /// <summary>Certifies one explicit finite scope using the expected current reporting revision.</summary>
    /// <param name="rootKey">The canonical series identity.</param>
    /// <param name="scopeKey">The exact server-generated season or episode scope key.</param>
    /// <param name="revision">The opaque revision of the displayed browse page.</param>
    /// <param name="policy">The cleanup conditions to evaluate without authorizing mutations.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>Complete finite membership and current eligibility; stale or unknown scopes are rejected.</returns>
    Task<TvScopeReview> ReviewAsync(string rootKey, string scopeKey, string revision, CleanupPolicy policy, CancellationToken ct);
}
