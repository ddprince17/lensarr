namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>A media server's contribution, with overlapping history providers already reconciled.</summary>
public sealed record PersonActivitySource
{
    /// <summary>The configured media-server connection identifier.</summary>
    public string ConnectionId { get; init; } = "";
    /// <summary>The configured name; the HTTP projection hides it from non-administrators.</summary>
    public string Name { get; init; } = "";
    /// <summary>The media-server platform.</summary>
    public ProviderKind Provider { get; init; }
    /// <summary>Platforms supplying the selected history for this server.</summary>
    public ProviderKind[] EvidenceProviders { get; init; } = [];
    /// <summary>Qualified sessions plus nonoverlapping native records in the selected period.</summary>
    public int RecordedPlays { get; init; }
    /// <summary>Requested-period duration and separately scoped server-reported reference totals.</summary>
    public WatchTimeMetrics WatchTime { get; init; } = new();
    /// <summary>The most recent completed import for this server.</summary>
    public DateTimeOffset? LastSuccessfulSync { get; init; }
    /// <summary>Whether the connection currently needs administrator attention.</summary>
    public bool NeedsAttention { get; init; }
}
