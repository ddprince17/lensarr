namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>Configuration, provenance and import health for one external platform.</summary>
public record Connection : Entity
{
    /// <summary>The configured external provider kind.</summary>
    public ProviderKind Kind { get; set; }
    /// <summary>The display name shown to the administrator or recipient.</summary>
    public string Name { get; set; } = "";
    /// <summary>The configured HTTP(S) service root, including any path prefix.</summary>
    public string BaseUrl { get; set; } = "";
    /// <summary>The encrypted provider credential; never expose it in API responses.</summary>
    public string SecretCiphertext { get; set; } = "";
    /// <summary>The optional encrypted Plex owner credential for account-directory enrichment; never expose it in API responses.</summary>
    public string? PlexAccountSecretCiphertext { get; set; }
    /// <summary>Whether this connection participates in current imports and reporting.</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>The associated media-server connection identifier.</summary>
    public string? MediaServerConnectionId { get; set; }
    /// <summary>The probed stable upstream server identity used to reject duplicate or replaced servers.</summary>
    public string? ServerIdentity { get; set; }
    /// <summary>The provider-reported software version when available.</summary>
    public string? Version { get; set; }
    /// <summary>Selected library identifiers; an empty selection means all applicable libraries.</summary>
    public string[] LibraryIds { get; set; } = [];
    /// <summary>Reviewed server-path mappings to shared storage identities.</summary>
    public List<StorageRoot> StorageRoots { get; set; } = [];
    /// <summary>The administrator-reviewed group of connections sharing media files, matched by title/episode and filename.</summary>
    public string? SharedMediaGroupId { get; set; }
    /// <summary>The optional administrator-confirmed earliest reliable history date; missing coverage is informational during cleanup.</summary>
    public DateTimeOffset? HistoryReliableSince { get; set; }
    /// <summary>The beginning of successfully imported authoritative detailed history.</summary>
    public DateTimeOffset? DetailedHistoryFrom { get; set; }
    /// <summary>The last successfully committed provider history-import revision, used for one-time corrective backfills.</summary>
    public int PlaybackHistoryVersion { get; set; }
    /// <summary>The last successfully committed native Jellyfin activity-import revision, independent of optional plugin history.</summary>
    public int ActivityHistoryVersion { get; set; }
    /// <summary>Whether an administrator explicitly enabled deletion through this connection.</summary>
    public bool DeletionEnabled { get; set; }
    /// <summary>Whether associated acquisition monitoring must be disabled before deletion.</summary>
    public bool UnmonitorBeforeDelete { get; set; }
    /// <summary>Whether Tautulli requires its credential in the query instead of a header.</summary>
    public bool LegacyQueryApiKey { get; set; }
    /// <summary>Whether to import the optional Jellyfin Playback Reporting plugin.</summary>
    public bool ImportPlaybackReporting { get; set; } = true;
    /// <summary>The configured maximum historical import lookback in days.</summary>
    public int HistoryImportDays { get; set; } = 3650;
    /// <summary>Whether to include labeled Plex runtime estimates or Jellyfin matched playback-activity intervals when measured duration is unavailable.</summary>
    public bool EstimateWatchTime { get; set; }
    /// <summary>The completion time of the last successful atomic provider import.</summary>
    public DateTimeOffset? LastSuccessfulSync { get; set; }
    /// <summary>The time of the most recent provider import attempt.</summary>
    public DateTimeOffset? LastAttempt { get; set; }
    /// <summary>A user-safe failure description without credentials or provider response bodies.</summary>
    public string? Error { get; set; }
    /// <summary>Missing capabilities or incomplete evidence that require administrator review.</summary>
    public string[] Warnings { get; set; } = [];
}
