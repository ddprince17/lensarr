namespace DavidHome.Lensarr.Models;

/// <summary>One bounded catalog page with display counts and an opaque revision for cursors and selection review.</summary>
/// <param name="Items">Only the requested visible season or episode rows.</param>
/// <param name="HasMore">Whether another matching row exists beyond this page.</param>
/// <param name="NextCursor">The continuation bound to this view, filters, scope, policy and revision.</param>
/// <param name="PageSize">The supported page size, independent of finite selection limits.</param>
/// <param name="TotalCount">The current matching metadata count, never an eligible-item count.</param>
/// <param name="Revision">The opaque reporting revision that produced this page.</param>
public sealed record TvBrowsePage(TvBrowseNode[] Items, bool HasMore, string? NextCursor, int PageSize, long TotalCount, string Revision);
