namespace DavidHome.Lensarr.Models;

/// <summary>A stable playback record whose evidence kind determines aggregation precedence.</summary>
public record PlayEvent : Entity
{
    /// <summary>The source connection identifier that scopes upstream identities.</summary>
    public string ConnectionId { get; set; } = "";
    /// <summary>The associated media-server connection identifier.</summary>
    public string MediaServerConnectionId { get; set; } = "";
    /// <summary>The media-server item identifier, scoped by the associated server connection.</summary>
    public string ExternalItemId { get; set; } = "";
    /// <summary>Content identity recorded by the history provider rather than inferred from the current item ID.</summary>
    public PlaybackContentIdentity? ContentIdentity { get; set; }
    /// <summary>Whether history could not be verified against the associated catalog and must be excluded from reporting.</summary>
    public bool ContentIdentityMismatch { get; set; }
    /// <summary>The provider account identifier, scoped by its source connection.</summary>
    public string ExternalUserId { get; set; } = "";
    /// <summary>The stable upstream history-row identifier used for repeat-import upserts.</summary>
    public string ExternalEventId { get; set; } = "";
    /// <summary>The reported or first-observed start of this playback session.</summary>
    public DateTimeOffset StartedAt { get; set; }
    /// <summary>The reported or last-observed session end, when known.</summary>
    public DateTimeOffset? EndedAt { get; set; }
    /// <summary>Measured or conservatively observed active viewing seconds, excluding known pauses.</summary>
    public double? ActiveSeconds { get; set; }
    /// <summary>Elapsed seconds from an unambiguous native playback start/stop pair, capped at runtime when known; never measured active viewing.</summary>
    public double? ActivityEstimatedSeconds { get; set; }
    /// <summary>The provider-reported content runtime, used only for optional estimates and never as measured session duration.</summary>
    public double? RuntimeSeconds { get; set; }
    /// <summary>Reported completion percentage when supported by the source.</summary>
    public double? ProgressPercent { get; set; }
    /// <summary>The evidence kind used to decide precedence, duration availability and count presentation.</summary>
    public EvidenceKind Evidence { get; set; }
    /// <summary>The provider&apos;s grouped-session reference for deduplicating split history rows.</summary>
    public string? SessionGroupId { get; set; }
    /// <summary>The display title supplied by the catalog or approved plan.</summary>
    public string? Title { get; set; }
    /// <summary>Whether this session has ended; authoritative history suppresses covered finalized samples.</summary>
    public bool Finalized { get; set; } = true;
}
