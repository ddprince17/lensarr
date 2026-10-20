namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>A credential-free title label used when selecting or reviewing explicit preservation entries.</summary>
/// <param name="Key">The canonical title key, or the retained key of an unavailable selection.</param>
/// <param name="Title">The title reported by the library, when retained.</param>
/// <param name="Kind">Movie or whole series, or null when historical metadata is unavailable.</param>
/// <param name="Year">The release year when known.</param>
/// <param name="Available">Whether the title is currently available from an enabled library connection.</param>
public sealed record PreservationTitle(string Key, string Title, MediaKind? Kind, int? Year, bool Available);
