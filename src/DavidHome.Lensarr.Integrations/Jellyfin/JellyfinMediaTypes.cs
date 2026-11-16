using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Integrations.Jellyfin;

/// <summary>Maps library CollectionTypeOptions to the distinct BaseItemKind values used by item and playback endpoints.</summary>
internal static class JellyfinMediaTypes
{
    internal const string BoxSet = "BoxSet";

    /// <summary>Recognizes virtual movie collections without inspecting titles or paths.</summary>
    internal static bool IsBoxSet(string? type) => string.Equals(type, BoxSet, StringComparison.OrdinalIgnoreCase);

    /// <summary>Selects supported catalog kinds from the library's declared collection type, including legacy untyped libraries.</summary>
    internal static MediaKind[] Catalog(string? collectionType) => collectionType?.Trim().ToLowerInvariant() switch
    {
        "movies" => [MediaKind.Movie],
        "tvshows" => [MediaKind.Series, MediaKind.Episode],
        "mixed" or "" or null => [MediaKind.Movie, MediaKind.Series, MediaKind.Episode],
        _ => []
    };

    /// <summary>Excludes series containers from counters and playback while retaining individual movie and episode kinds.</summary>
    internal static MediaKind[] Playable(string? collectionType) => [.. Catalog(collectionType).Where(kind => kind != MediaKind.Series)];

    /// <summary>Serializes supported BaseItemKind names in a stable order for the provider's comma-delimited query parameters.</summary>
    internal static string Filter(IEnumerable<MediaKind> kinds) => string.Join(',', kinds.Distinct().Order());
}
