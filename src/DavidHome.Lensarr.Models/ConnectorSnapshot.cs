namespace DavidHome.Lensarr.Models;

/// <summary>A complete normalized provider import that is committed atomically.</summary>
public record ConnectorSnapshot
{
    /// <summary>Verified provider identity and capability information from this complete import.</summary>
    public ProbeResult? Probe { get; init; }
    /// <summary>Permission observations from existing provider directory responses; never inferred from account presence.</summary>
    public List<AccountLibraryAccess> LibraryAccess { get; init; } = [];
    /// <summary>Whether absent accounts in this permission directory are authoritatively removed.</summary>
    public bool LibraryAccessComplete { get; init; }
    /// <summary>The normalized catalog documents or result elements.</summary>
    public List<SourceItem> Items { get; init; } = [];
    /// <summary>Provider account documents imported without name-based automatic person matching.</summary>
    public List<ExternalUser> Users { get; init; } = [];
    /// <summary>Stable detailed, native or observed playback records, separate from provider counters.</summary>
    public List<PlayEvent> Events { get; init; } = [];
    /// <summary>Provider all-time per-user usage snapshots that never add to qualified session counts.</summary>
    public List<UsageCounter> Counters { get; init; } = [];
    /// <summary>A complete all-time server duration snapshot; null retains previous evidence after an optional capability failure.</summary>
    public ServerWatchTime? WatchTime { get; init; }
    /// <summary>Provider request documents, which never contribute to viewing statistics.</summary>
    public List<MediaRequest> Requests { get; init; } = [];
    /// <summary>Whether absence from this snapshot can safely mark a prior source item unavailable.</summary>
    public bool CatalogComplete { get; init; }
    /// <summary>The beginning of successfully imported authoritative detailed history.</summary>
    public DateTimeOffset? DetailedHistoryFrom { get; init; }
    /// <summary>The provider history-import revision completed by this snapshot; null leaves the saved revision unchanged.</summary>
    public int? PlaybackHistoryVersion { get; init; }
    /// <summary>The native activity-import revision completed atomically by this snapshot; null retains the saved revision.</summary>
    public int? ActivityHistoryVersion { get; init; }
    /// <summary>Missing capabilities or incomplete evidence that require administrator review.</summary>
    public string[] Warnings { get; init; } = [];
}
