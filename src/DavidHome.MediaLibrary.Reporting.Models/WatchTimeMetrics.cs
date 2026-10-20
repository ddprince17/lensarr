namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>Viewing duration with explicit scope and provenance; aggregate totals never create playback records.</summary>
public sealed record WatchTimeMetrics
{
    /// <summary>Requested-period hours, including explicitly enabled runtime estimates and choosing one duration source per media server.</summary>
    public double? Hours { get; init; }
    /// <summary>The measured or provider-reported portion of the requested-period hours, excluding estimates.</summary>
    public double? KnownHours { get; init; }
    /// <summary>Full-runtime estimates from eligible dated records and all-time counters; null means no estimates were included.</summary>
    public double? EstimatedHours { get; init; }
    /// <summary>The number of deduplicated dated plays and residual counter plays contributing runtime estimates.</summary>
    public int EstimatedPlays { get; init; }
    /// <summary>The all-time Jellyfin counter portion of estimated hours, excluding overlapping dated session records.</summary>
    public double? CounterEstimatedHours { get; init; }
    /// <summary>The residual Jellyfin counter plays estimated without assigning fabricated playback dates.</summary>
    public int CounterEstimatedPlays { get; init; }
    /// <summary>Selected plays with neither valid measured duration nor an applicable runtime estimate.</summary>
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
