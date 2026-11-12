using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Contracts;

/// <summary>Indexed exact-scope details without finite action membership limits or root fallbacks.</summary>
public interface ITvScopeQueries
{
    /// <summary>Reads the exact root/season/episode overview and bounded parent context.</summary>
    /// <param name="rootKey">The canonical root identity.</param>
    /// <param name="scopeKey">The exact scope, including rootKey for a root overview.</param>
    /// <param name="request">Period and optional exact source/server intersections.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>Actual scoped overview facts; invalid scopes are rejected.</returns>
    Task<TvScopeOverview> OverviewAsync(string rootKey, string scopeKey, ListingRequest request, CancellationToken ct);

    /// <summary>Pages only viewers with applicable recorded activity in this exact scope.</summary>
    /// <param name="rootKey">The canonical root identity.</param>
    /// <param name="scopeKey">The exact root or child scope.</param>
    /// <param name="request">Period, source/server and bounded paging controls.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>One scope-bound page of canonical viewer facts.</returns>
    Task<CursorPage<TitleViewerMetrics>> ViewersAsync(string rootKey, string scopeKey, ListingRequest request, CancellationToken ct);

    /// <summary>Pages complete current file membership lazily without an action-certification cap.</summary>
    /// <param name="rootKey">The canonical root identity.</param>
    /// <param name="scopeKey">The exact root or child scope.</param>
    /// <param name="connectionId">An optional current source-connection intersection.</param>
    /// <param name="request">Exact source/server and bounded paging controls.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>One file page from the actual scope.</returns>
    Task<CursorPage<TvScopeFile>> FilesAsync(string rootKey, string scopeKey, string? connectionId, ListingRequest request, CancellationToken ct);
}
