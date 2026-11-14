namespace DavidHome.Lensarr.Models;

/// <summary>One playback history record with viewer and connection metadata for display.</summary>
public sealed record MediaHistoryRecord
{
    /// <summary>The stable imported playback identifier.</summary>
    public string Id { get; init; } = "";

    /// <summary>The canonical series key when the record belongs to a series, or null for movies.</summary>
    public string? SeriesKey { get; init; }

    /// <summary>The canonical series title when the record belongs to a series, or null for movies.</summary>
    public string? SeriesTitle { get; init; }

    /// <summary>The exact available catalog source identifier, or null for unavailable or unidentified source items.</summary>
    public string? SourceItemId { get; init; }

    /// <summary>The media-server connection that scopes the playback's item identity.</summary>
    public string MediaServerConnectionId { get; init; } = "";

    /// <summary>The display title of the movie or episode.</summary>
    public string Title { get; init; } = "";

    /// <summary>The person identifier who watched, or null for unlinked/unmapped viewers.</summary>
    public string? PersonId { get; init; }

    /// <summary>The canonical displayed name of the viewer, safe for rendering.</summary>
    public string PersonName { get; init; } = "";

    /// <summary>The role-safe connection name for display, redacted for non-admins.</summary>
    public string ConnectionName { get; init; } = "";

    /// <summary>The media-server connection kind (Plex, Jellyfin, etc.).</summary>
    public ProviderKind MediaServer { get; init; }

    /// <summary>The provider supplying the selected evidence, such as Tautulli.</summary>
    public ProviderKind Provider { get; init; }

    /// <summary>The evidence kind retained after source precedence.</summary>
    public EvidenceKind Evidence { get; init; }

    /// <summary>The original session start or native viewed-at timestamp.</summary>
    public DateTimeOffset StartedAt { get; init; }

    /// <summary>The captured progress percentage, when valid.</summary>
    public double? ProgressPercent { get; init; }

    /// <summary>The provider-reported episode season, including zero for Specials; null means unknown.</summary>
    public int? SeasonNumber { get; init; }

    /// <summary>The provider-reported episode number within its season; null means unknown.</summary>
    public int? EpisodeNumber { get; init; }

    /// <summary>Whether measured duration meets the configured play threshold.</summary>
    public bool Qualified { get; init; }

    /// <summary>Measured or explicitly enabled estimated hours for this record.</summary>
    public WatchTimeMetrics WatchTime { get; init; } = new();
}
