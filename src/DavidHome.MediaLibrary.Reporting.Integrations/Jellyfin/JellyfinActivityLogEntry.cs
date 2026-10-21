namespace DavidHome.MediaLibrary.Reporting.Integrations.Jellyfin;

/// <summary>Only the stable identifiers, event kind and timestamp needed from Jellyfin's native activity log.</summary>
internal sealed record JellyfinActivityLogEntry
{
    /// <summary>The activity row identifier, not a playback session identifier.</summary>
    public long Id { get; init; }
    /// <summary>The exact native activity kind.</summary>
    public string? Type { get; init; }
    /// <summary>The provider-recorded instant, preserving its time zone.</summary>
    public DateTimeOffset? Date { get; init; }
    /// <summary>The provider account identifier when available.</summary>
    public string? UserId { get; init; }
    /// <summary>The exact provider content identifier when available.</summary>
    public string? ItemId { get; init; }
}
