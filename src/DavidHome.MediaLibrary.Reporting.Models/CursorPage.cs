namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>A bounded result page; a look-ahead row replaces an expensive exact count.</summary>
/// <typeparam name="T">The result item type.</typeparam>
/// <param name="Items">The items selected for this page.</param>
/// <param name="HasMore">Whether a following page was observed.</param>
/// <param name="NextCursor">The next page boundary, or null after the final page.</param>
/// <param name="PageSize">The maximum number of items requested.</param>
public sealed record CursorPage<T>(T[] Items, bool HasMore, string? NextCursor, int PageSize);
