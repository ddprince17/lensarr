namespace DavidHome.Lensarr.Models;

/// <summary>Exact Sonarr episode addresses reviewed before any monitoring mutation.</summary>
public sealed record EpisodeMonitoringPlan
{
    /// <summary>The verified parent series TVDB identity, never an episode TVDB identity.</summary>
    public string SeriesTvdbId { get; init; } = "";
    /// <summary>The manager's verified series identifier.</summary>
    public int SeriesId { get; init; }
    /// <summary>The exact manager episode identifiers included in the monitoring operation.</summary>
    public int[] EpisodeIds { get; init; } = [];
    /// <summary>The selected media-server source identities used to resolve this operation.</summary>
    public string[] SourceItemIds { get; init; } = [];
    /// <summary>A digest of episode/file membership and the verified manager address.</summary>
    public string Fingerprint { get; init; } = "";
}
