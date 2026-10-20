namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>A bounded, path-free preview of an imported title.</summary>
/// <param name="Id">The provider-scoped source identity.</param>
/// <param name="Title">The imported display title.</param>
/// <param name="Kind">Movie or series; episodes are counted separately.</param>
/// <param name="IsNew">Whether this source identity was first seen in this import.</param>
public sealed record SyncedTitle(string Id, string Title, MediaKind Kind, bool IsNew);
