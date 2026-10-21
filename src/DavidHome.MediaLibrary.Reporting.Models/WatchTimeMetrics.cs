namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>Viewing duration with explicit scope and provenance; aggregate totals never create playback records.</summary>
public sealed record WatchTimeMetrics
{
    /// <summary>Requested-period hours, including explicitly enabled estimates and choosing one duration source per media server.</summary>
    public double? Hours { get; init; }
    /// <summary>The measured or provider-reported portion of the requested-period hours, excluding estimates.</summary>
    public double? KnownHours { get; init; }
    /// <summary>Optional Plex runtime estimates and Jellyfin activity-interval estimates; null means no estimates were included.</summary>
    public double? EstimatedHours { get; init; }
    /// <summary>The number of deduplicated dated plays contributing estimates.</summary>
    public int EstimatedPlays { get; init; }
    /// <summary>The Jellyfin playback-activity portion of estimated hours, excluding overlapping measured records.</summary>
    public double? ActivityEstimatedHours { get; init; }
    /// <summary>The number of matched Jellyfin playback start/stop intervals contributing estimates.</summary>
    public int ActivityEstimatedPlays { get; init; }
    /// <summary>Retained for v1 API compatibility; retired counter-based estimates always return null.</summary>
    public double? CounterEstimatedHours => null;
    /// <summary>Retained for v1 API compatibility; counters no longer contribute estimated plays.</summary>
    public int CounterEstimatedPlays => 0;
    /// <summary>Selected plays with neither valid measured duration nor an applicable estimate.</summary>
    public int MissingDurationPlays { get; init; }
    /// <summary>A readable description of the sources used for the requested-period hours.</summary>
    public string Source { get; init; } = "Duration unavailable";
    /// <summary>Plex-reported movie and TV hours across all server libraries and all retained years, independent of the requested period.</summary>
    public double? PlexAllTimeHours { get; init; }
    /// <summary>The movie portion of the separately labeled Plex all-time, all-library totals.</summary>
    public double? PlexAllTimeMovieHours { get; init; }
    /// <summary>The TV episode portion of the separately labeled Plex all-time, all-library totals.</summary>
    public double? PlexAllTimeSeriesHours { get; init; }
    /// <summary>The oldest refresh time among the Plex totals included, so cached data never acquires a newer date after a failed refresh.</summary>
    public DateTimeOffset? PlexUpdatedAt { get; init; }
}
