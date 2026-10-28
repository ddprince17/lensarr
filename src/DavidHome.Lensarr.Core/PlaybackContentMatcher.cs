using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Verifies historical content without treating a server item identifier as a permanent identity.</summary>
public static class PlaybackContentMatcher
{
    /// <summary>Compares trusted GUIDs or complete identifying metadata, rejecting conflicting or insufficient evidence.</summary>
    /// <param name="history">The identity captured when the provider recorded the playback.</param>
    /// <param name="source">The current or retained catalog metadata for the reported item identifier.</param>
    /// <returns>Whether both records identify the same content.</returns>
    public static bool Matches(PlaybackContentIdentity? history, SourceItem? source)
    {
        if (history is null || source is null || history.Kind != source.Kind)
        {
            return false;
        }

        var historicalGuid = ParseGuid(history.Guid);
        var currentGuid = ParseGuid(source.ContentGuid);
        if (historicalGuid is { } historical)
        {
            if (currentGuid is { } current && historical.Provider == current.Provider)
            {
                return string.Equals(historical.Id, current.Id, StringComparison.OrdinalIgnoreCase);
            }

            // Legacy episode agent GUIDs can contain a series ID and episode coordinates.
            // Those are not the standalone episode IDs in ProviderIds.
            if (!historical.Id.Contains('/') && source.ProviderIds.TryGetValue(historical.Provider, out var providerId))
            {
                return string.Equals(historical.Id, providerId, StringComparison.OrdinalIgnoreCase);
            }
        }

        if (!SameTitle(history.Title, source.Title) || history.Year is > 0 && source.Year is > 0 && history.Year != source.Year)
        {
            return false;
        }

        return history.Kind switch
        {
            MediaKind.Movie => history.Year is > 0 && history.Year == source.Year,
            MediaKind.Episode => SameTitle(history.SeriesTitle, source.SeriesTitle) &&
                history.SeasonNumber is >= 0 && history.SeasonNumber == source.SeasonNumber &&
                history.EpisodeNumber is > 0 && history.EpisodeNumber == source.EpisodeNumber,
            _ => false
        };
    }

    private static bool SameTitle(string? left, string? right) => !string.IsNullOrWhiteSpace(left) &&
        !string.IsNullOrWhiteSpace(right) && string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);

    private static (string Provider, string Id)? ParseGuid(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var parts = value.Trim().Split("://", 2, StringSplitOptions.None);
        if (parts.Length != 2)
        {
            return null;
        }

        var provider = parts[0].ToLowerInvariant() switch
        {
            "plex" => "plex",
            "imdb" or "com.plexapp.agents.imdb" => "imdb",
            "tmdb" or "com.plexapp.agents.themoviedb" => "tmdb",
            "tvdb" or "com.plexapp.agents.thetvdb" => "tvdb",
            _ => null
        };
        var id = parts[1].Split('?', 2)[0].TrimEnd('/');
        return provider is not null && id.Length > 0 ? (provider, id) : null;
    }
}
