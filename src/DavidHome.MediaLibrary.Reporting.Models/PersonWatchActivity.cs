namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>One selected playback record with safe display metadata and duration provenance.</summary>
public sealed record PersonWatchActivity
{
    /// <summary>The stable imported playback identifier.</summary>
    public string Id { get; init; } = "";
    /// <summary>The current or retained movie or episode title.</summary>
    public string Title { get; init; } = "";
    /// <summary>The parent series title for an episode, when retained.</summary>
    public string? SeriesTitle { get; init; }
    /// <summary>The movie or episode kind, if available.</summary>
    public MediaKind? Kind { get; init; }
    /// <summary>The original playback start, independent of import time.</summary>
    public DateTimeOffset StartedAt { get; init; }
    /// <summary>The associated Plex or Jellyfin server kind.</summary>
    public ProviderKind MediaServer { get; init; }
    /// <summary>The provider supplying the selected evidence, such as Tautulli.</summary>
    public ProviderKind Provider { get; init; }
    /// <summary>The evidence kind retained after source precedence.</summary>
    public EvidenceKind Evidence { get; init; }
    /// <summary>Whether measured duration meets the configured play threshold.</summary>
    public bool Qualified { get; init; }
    /// <summary>Measured or explicitly enabled estimated hours for this record.</summary>
    public WatchTimeMetrics WatchTime { get; init; } = new();
}
