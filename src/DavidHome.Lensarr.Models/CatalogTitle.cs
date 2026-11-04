namespace DavidHome.Lensarr.Models;

/// <summary>A logical movie or series with source editions, verified assets and metadata provenance.</summary>
public record CatalogTitle
{
    /// <summary>The stable logical-title key used in reporting, exceptions and cleanup.</summary>
    public string Key { get; init; } = "";
    /// <summary>The selected scope, separate from movie/series metadata kind.</summary>
    public CleanupScopeKind ScopeKind { get; init; }
    /// <summary>The canonical movie/series identity inherited by a finite child scope.</summary>
    public string? ParentTitleKey { get; init; }
    /// <summary>The actual series roots; partial operations never delete these addresses.</summary>
    public SourceItem[] ParentSources { get; init; } = [];
    /// <summary>The selected season, including Specials zero; null means unknown.</summary>
    public int? SeasonNumber { get; init; }
    /// <summary>The selected episode number; null means no exact episode selection.</summary>
    public int? EpisodeNumber { get; init; }
    /// <summary>The number of distinct episode coordinates captured in this scope.</summary>
    public int EpisodeCount { get; init; }
    /// <summary>Safety reasons that prevent certifying this finite episode inventory.</summary>
    public string[] ScopeReasons { get; init; } = [];
    /// <summary>Previous logical-title identifiers retained so saved exceptions survive reconciliation.</summary>
    public string[] Aliases { get; init; } = [];
    /// <summary>The display title supplied by the catalog or approved plan.</summary>
    public string Title { get; init; } = "";
    /// <summary>The catalog media kind.</summary>
    public MediaKind Kind { get; init; }
    /// <summary>The release year, when reported by a source.</summary>
    public int? Year { get; init; }
    /// <summary>Root movie or series source documents represented by this logical title.</summary>
    public SourceItem[] Sources { get; init; } = [];
    /// <summary>Source movie or episode documents that own this title&apos;s physical media files.</summary>
    public SourceItem[] Leaves { get; init; } = [];
    /// <summary>Genre metadata values; populated values in this group match by OR.</summary>
    public string[] Genres { get; init; } = [];
    /// <summary>Tag metadata values; populated values in this group match by OR.</summary>
    public string[] Tags { get; init; } = [];
    /// <summary>Collection metadata values; populated values in this group match by OR.</summary>
    public string[] Collections { get; init; } = [];
    /// <summary>Content certification values supported by local metadata.</summary>
    public string[] Ratings { get; init; } = [];
    /// <summary>Selected library identifiers; an empty selection means all applicable libraries.</summary>
    public string[] LibraryIds { get; init; } = [];
    /// <summary>The earliest source-reported catalog arrival, without claiming lost pre-migration history.</summary>
    public DateTimeOffset? FirstAvailableAt { get; init; }
    /// <summary>The application&apos;s preserved first observation of the source item or logical title.</summary>
    public DateTimeOffset FirstObservedAt { get; init; }
    /// <summary>The latest known source-item or episode addition used to prevent premature cleanup.</summary>
    public DateTimeOffset LatestAddedAt { get; init; }
    /// <summary>Estimated unique physical bytes; null preserves unknown size information.</summary>
    public long? EstimatedBytes { get; init; }
    /// <summary>Normalized physical file identities; verified shared assets are counted once.</summary>
    public string[] AssetKeys { get; init; } = [];
    /// <summary>Exact source/path references retained to detect one file catalogued under multiple logical titles.</summary>
    public string[] FileReferenceKeys { get; init; } = [];
    /// <summary>Whether a linked connection reports several different paths for the same title/episode and filename.</summary>
    public bool AmbiguousFileNames { get; init; }
    /// <summary>Whether shared-server path assertions, sizes and provider identities are consistent.</summary>
    public bool SharedAssetsVerified { get; init; }
    /// <summary>A hash of approved metadata, source identities and normalized physical file inventory.</summary>
    public string Fingerprint { get; init; } = "";
}
