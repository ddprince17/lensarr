namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>The external platform implemented by a connector.</summary>
public enum ProviderKind
{
    /// <summary>Plex Media Server catalog, native history and live sessions.</summary>
    Plex,
    /// <summary>Jellyfin catalog, per-user counters, live sessions and optional plugin history.</summary>
    Jellyfin,
    /// <summary>Detailed grouped history for an associated Plex server.</summary>
    Tautulli,
    /// <summary>Explicit media requests and requester metadata.</summary>
    Seerr,
    /// <summary>Membership and invitation metrics, independent of playback evidence.</summary>
    Wizarr,
    /// <summary>Optional movie acquisition monitoring control.</summary>
    Radarr,
    /// <summary>Optional series acquisition monitoring control.</summary>
    Sonarr
}
