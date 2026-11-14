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

    /// <summary>Reads one bounded page of current source-copy choices without certifying membership.</summary>
    /// <param name="rootKey">The canonical series identity.</param>
    /// <param name="scopeKey">The current indexed season or episode scope.</param>
    /// <param name="request">Search and bounded page controls.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>Actual source choices without file inventories or proof fields.</returns>
    Task<CursorPage<TvSourceChoice>> SourcesAsync(string rootKey, string scopeKey, ListingRequest request, CancellationToken ct);

    /// <summary>Pages one authorized person's selected events intersected with current exact scope membership.</summary>
    /// <param name="rootKey">The canonical series identity.</param>
    /// <param name="scopeKey">The current indexed season or episode scope.</param>
    /// <param name="personId">The person authorized by the HTTP boundary.</param>
    /// <param name="request">Period, optional source copy and bounded page controls.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>Only the requested person's selected playback records for this scope.</returns>
    Task<CursorPage<PersonWatchActivity>> ActivityAsync(string rootKey, string scopeKey, string personId, ListingRequest request, CancellationToken ct);
    /// <summary>Pages exact-scope history with viewer filters intersected with the authorized person.</summary>
    /// <param name="rootKey">Canonical catalog root.</param>
    /// <param name="scopeKey">Exact root, season or episode scope.</param>
    /// <param name="request">Bounded history filters.</param>
    /// <param name="authorizedPersonId">Canonical self, or null for an administrator.</param>
    /// <param name="ct">Request cancellation.</param>
    /// <returns>Up to four chronological playback records.</returns>
    Task<CursorPage<MediaHistoryRecord>> HistoryAsync(string rootKey, string scopeKey, ListingRequest request, string? authorizedPersonId, CancellationToken ct);

    /// <summary>Pages current season choices for a master series.</summary>
    /// <param name="rootKey">Canonical series root.</param>
    /// <param name="request">Paging controls.</param>
    /// <param name="ct">Request cancellation.</param>
    /// <returns>A bounded season page.</returns>
    Task<CursorPage<TvScopeContext>> SeasonsAsync(string rootKey, ListingRequest request, CancellationToken ct);
}
