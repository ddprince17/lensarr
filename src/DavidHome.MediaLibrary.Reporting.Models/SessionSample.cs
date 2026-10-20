namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>The last playback observation used to accumulate conservative active duration.</summary>
public record SessionSample : Entity
{
    /// <summary>The source connection identifier that scopes upstream identities.</summary>
    public string ConnectionId { get; set; } = "";
    /// <summary>The provider-scoped live session identifier.</summary>
    public string SessionId { get; set; } = "";
    /// <summary>The media-server item identifier, scoped by the associated server connection.</summary>
    public string ExternalItemId { get; set; } = "";
    /// <summary>The provider account identifier, scoped by its source connection.</summary>
    public string ExternalUserId { get; set; } = "";
    /// <summary>The reported or first-observed start of this playback session.</summary>
    public DateTimeOffset StartedAt { get; set; }
    /// <summary>The last successful live session observation time.</summary>
    public DateTimeOffset LastSampleAt { get; set; }
    /// <summary>The sampled playback position, excluding negative values.</summary>
    public double PositionSeconds { get; set; }
    /// <summary>Measured or conservatively observed active viewing seconds, excluding known pauses.</summary>
    public double ActiveSeconds { get; set; }
    /// <summary>Whether playback was paused at the sample time.</summary>
    public bool Paused { get; set; }
    /// <summary>Reported completion percentage when supported by the source.</summary>
    public double? ProgressPercent { get; set; }
}
