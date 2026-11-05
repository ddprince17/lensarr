namespace DavidHome.Lensarr.Models;

/// <summary>Globally selected direct matches with revision-bound paging and bounded context.</summary>
/// <param name="Items">Only the requested direct match rows.</param>
/// <param name="HasMore">Whether another direct match exists.</param>
/// <param name="NextCursor">The continuation bound to query, filters, policy and projection revision.</param>
/// <param name="PageSize">The bounded page size.</param>
/// <param name="TotalCount">The count of direct hits, excluding ancestor context.</param>
/// <param name="Revision">The current reporting projection revision.</param>
public sealed record TvDiscoveryPage(TvDiscoveryHit[] Items, bool HasMore, string? NextCursor, int PageSize, long TotalCount, string Revision);
