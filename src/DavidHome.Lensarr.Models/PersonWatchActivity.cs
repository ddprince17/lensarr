namespace DavidHome.Lensarr.Models;

/// <summary>One selected playback record with safe display metadata and duration provenance.</summary>
public sealed record PersonWatchActivity
{
    /// <summary>The stable imported playback identifier.</summary>
    public string Id { get; init; } = "";
    /// <summary>The canonical movie or series key, when the retained item relationship is known.</summary>
    public string? TitleKey { get; init; }
    /// <summary>The exact available catalog source identifier, or null for unavailable or unidentified source items.</summary>
    public string? SourceItemId { get; init; }
    /// <summary>The media-server connection that scopes the playback's item identity.</summary>
    public string MediaServerConnectionId { get; init; } = "";
    /// <summary>The current or retained movie or episode title.</summary>
    public string Title { get; init; } = "";
    /// <summary>The parent series title for an episode, when retained.</summary>
    public string? SeriesTitle { get; init; }
    /// <summary>The movie or episode kind, if available.</summary>
    public MediaKind? Kind { get; init; }
    /// <summary>The provider-reported episode season, including zero for Specials; null means unknown.</summary>
    public int? SeasonNumber { get; init; }
    /// <summary>The provider-reported episode number within its season; null means unknown.</summary>
    public int? EpisodeNumber { get; init; }
    /// <summary>The captured progress percentage, when valid; qualification does not establish completion.</summary>
    public double? ProgressPercent { get; init; }
    /// <summary>The original session start or native viewed-at timestamp, independent of import time.</summary>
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
