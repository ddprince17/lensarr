namespace DavidHome.Lensarr.Models;

/// <summary>One approved title inventory and its persisted, independently tracked deletion outcome.</summary>
public record CleanupTarget
{
    /// <summary>The stable logical-title identifier, resolved through retained aliases.</summary>
    public string ItemKey { get; set; } = "";
    /// <summary>The canonical series/movie identity for entitlement and inherited safeguards.</summary>
    public string? ParentTitleKey { get; set; }
    /// <summary>The exact whole-title, season or episode selection.</summary>
    public CleanupScopeKind ScopeKind { get; set; }
    /// <summary>The selected season, with zero reserved for Specials.</summary>
    public int? SeasonNumber { get; set; }
    /// <summary>The selected episode number when this is a single episode scope.</summary>
    public int? EpisodeNumber { get; set; }
    /// <summary>The immutable selected episode source identities, never implicitly expanded.</summary>
    public string[] EpisodeSourceItemIds { get; set; } = [];
    /// <summary>Readable selected members retained in notices, review and history.</summary>
    public string[] EpisodeLabels { get; set; } = [];
    /// <summary>The exact selected source libraries, rather than a candidate-only policy filter.</summary>
    public string[] LibraryIds { get; set; } = [];
    /// <summary>The display title supplied by the catalog or approved plan.</summary>
    public string Title { get; set; } = "";
    /// <summary>A hash of approved metadata, source identities and normalized physical file inventory.</summary>
    public string Fingerprint { get; set; } = "";
    /// <summary>Frozen authoritative physical-reference identities; never exposed as ownership error details.</summary>
    public string[] FileReferenceKeys { get; set; } = [];
    /// <summary>The stable source documents represented by this logical title or approved target.</summary>
    public string[] SourceItemIds { get; set; } = [];
    /// <summary>Normalized physical file identities; verified shared assets are counted once.</summary>
    public string[] AssetKeys { get; set; } = [];
    /// <summary>Domain-separated opaque frozen asset-set proof captured only for a newly issued private notice; never a deletion authorization.</summary>
    public string NoticeAssetFingerprint { get; set; } = "";
    /// <summary>Estimated unique physical bytes; null preserves unknown size information.</summary>
    public long? EstimatedBytes { get; set; }
    /// <summary>The reviewed removal or preservation justification.</summary>
    public string Reason { get; set; } = "";
    /// <summary>The persisted workflow or provider-request state.</summary>
    public TargetStatus Status { get; set; }
    /// <summary>The user-safe per-title deletion outcome or reason the title was skipped.</summary>
    public string? Result { get; set; }
    /// <summary>The time the irreversible deletion attempt was persisted before the provider call.</summary>
    public DateTimeOffset? AttemptedAt { get; set; }
    /// <summary>Source owners that successfully accepted permanent media deletion.</summary>
    public string[] DeletedSourceItemIds { get; set; } = [];
    /// <summary>The explicitly reviewed operations and their individually persisted outcomes.</summary>
    public List<CleanupAction> Actions { get; set; } = [];
    /// <summary>Whether the administrator's final review included this title for deletion.</summary>
    public bool ExecutionIncluded { get; set; }
}
