namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>A complete server-reported snapshot of all-time movie and episode viewing duration.</summary>
public sealed record ServerWatchTime : Entity
{
    /// <summary>The media-server connection that supplied these totals.</summary>
    public string ConnectionId { get; init; } = "";
    /// <summary>The verified upstream server identity; totals cannot move to a different server.</summary>
    public string ServerIdentity { get; init; } = "";
    /// <summary>When the complete duration snapshot was retrieved, independently of history cursors.</summary>
    public DateTimeOffset ObservedAt { get; init; }
    /// <summary>Distinct movie or episode buckets accepted, excluding duplicate resolutions and rows.</summary>
    public int BucketCount { get; init; }
    /// <summary>Provider account totals across all server libraries, including titles no longer in the catalog.</summary>
    public ServerUserWatchTime[] Users { get; init; } = [];
}
