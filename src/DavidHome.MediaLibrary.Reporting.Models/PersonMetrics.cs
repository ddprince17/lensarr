namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>Canonical-person activity, preferences and linked platform accounts.</summary>
public record PersonMetrics
{
    /// <summary>The canonical person represented by these statistics.</summary>
    public Person Person { get; init; } = new();
    /// <summary>Qualified session plays after source precedence and stable event deduplication.</summary>
    public int Plays { get; init; }
    /// <summary>Native records without active duration, displayed separately from qualified plays.</summary>
    public int NativeHistoryPlays { get; init; }
    /// <summary>Qualified measured sessions plus nonoverlapping native watch records; provider counters are excluded.</summary>
    public int RecordedPlays => Plays + NativeHistoryPlays;
    /// <summary>An all-time provider counter snapshot; null means no applicable counter evidence.</summary>
    public int? ProviderPlayCount { get; init; }
    /// <summary>Whether preferences use session evidence or the labeled all-time counter fallback.</summary>
    public string FavoriteBasis { get; init; } = "sessions";
    /// <summary>Viewing hours for the requested period, including explicitly enabled and separately identified runtime estimates.</summary>
    public double? WatchHours => WatchTime.Hours;
    /// <summary>Requested-period duration and separately labeled Plex all-time server totals with provenance.</summary>
    public WatchTimeMetrics WatchTime { get; init; } = new();
    /// <summary>Distinct logical titles with known applicable activity for this person.</summary>
    public int UniqueTitles { get; init; }
    /// <summary>The person&apos;s most popular movie based on the labeled evidence basis.</summary>
    public string? FavoriteMovie { get; init; }
    /// <summary>The person&apos;s most popular series based on the labeled evidence basis.</summary>
    public string? FavoriteSeries { get; init; }
    /// <summary>The latest available playback timestamp across applicable evidence.</summary>
    public DateTimeOffset? LastPlayedAt { get; init; }
    /// <summary>Provider accounts explicitly or verifiably linked to this canonical person.</summary>
    public ExternalUser[] Accounts { get; init; } = [];
}
