namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>A provider&apos;s mutable all-time per-user play counter, separate from session evidence.</summary>
public record UsageCounter : Entity
{
    /// <summary>The source connection identifier that scopes upstream identities.</summary>
    public string ConnectionId { get; set; } = "";
    /// <summary>The media-server item identifier, scoped by the associated server connection.</summary>
    public string ExternalItemId { get; set; } = "";
    /// <summary>The provider's shared user-data item key when alternate media versions reuse the same counter.</summary>
    public string? ProviderItemKey { get; set; }
    /// <summary>The provider account identifier, scoped by its source connection.</summary>
    public string ExternalUserId { get; set; } = "";
    /// <summary>The provider&apos;s mutable all-time play counter, separate from qualified session counts.</summary>
    public int PlayCount { get; set; }
    /// <summary>The latest available playback timestamp across applicable evidence.</summary>
    public DateTimeOffset? LastPlayedAt { get; set; }
    /// <summary>Whether an unfinished resume position blocks cleanup.</summary>
    public bool HasResumePosition { get; set; }
    /// <summary>The timestamp when this provider snapshot or counter was observed.</summary>
    public DateTimeOffset ObservedAt { get; set; }
}
