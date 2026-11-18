namespace DavidHome.Lensarr.Models;

/// <summary>One bounded immutable snapshot page; display freshness never grants execution authority.</summary>
/// <typeparam name="T">One captured item, operation, file or label.</typeparam>
/// <param name="Items">Only this page's rows.</param>
/// <param name="HasMore">Whether a next row was observed.</param>
/// <param name="NextCursor">The boundary bound to plan revision, generation, parent and page size.</param>
/// <param name="PageSize">The bounded requested size.</param>
/// <param name="TotalCount">The complete count for this page's collection.</param>
/// <param name="EligibleCount">The complete eligible item count for the review.</param>
/// <param name="Generation">The exact immutable generation displayed.</param>
/// <param name="BatchRevision">The exact plan revision displayed.</param>
/// <param name="Stale">Whether the displayed snapshot is non-authoritative.</param>
public sealed record CleanupReviewPage<T>(T[] Items, bool HasMore, string? NextCursor, int PageSize, int TotalCount,
    int EligibleCount, long Generation, int BatchRevision, bool Stale);
