namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>A canonical person's activity for one title, with native, measured and estimated evidence kept separate.</summary>
public sealed record TitleViewerMetrics
{
    /// <summary>The canonical person identifier.</summary>
    public string Id { get; init; } = "";
    /// <summary>The reviewed display name or identifiable account fallback.</summary>
    public string Name { get; init; } = "";
    /// <summary>Qualified measured session plays.</summary>
    public int Plays { get; init; }
    /// <summary>Nonoverlapping native playback records.</summary>
    public int NativeHistoryPlays { get; init; }
    /// <summary>Qualified sessions plus native records, excluding mutable provider counters.</summary>
    public int RecordedPlays => Plays + NativeHistoryPlays;
    /// <summary>The all-time provider count; null when unavailable or a rolling period is selected.</summary>
    public int? ProviderPlayCount { get; init; }
    /// <summary>Known and explicitly enabled estimated watch hours.</summary>
    public double? WatchHours => WatchTime.Hours;
    /// <summary>The title-specific duration sources and approximation metadata.</summary>
    public WatchTimeMetrics WatchTime { get; init; } = new();
    /// <summary>The latest known playback instant for this title and person.</summary>
    public DateTimeOffset? LastPlayedAt { get; init; }
}
