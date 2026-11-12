namespace DavidHome.Lensarr.Models;

/// <summary>A provider-scoped catalog item, retaining source dates, metadata and file inventory.</summary>
public record SourceItem : Entity
{
    /// <summary>The source connection identifier that scopes upstream identities.</summary>
    public string ConnectionId { get; set; } = "";
    /// <summary>The identifier supplied by the source provider, scoped by connection.</summary>
    public string ExternalId { get; set; } = "";
    /// <summary>The provider-scoped library identifier.</summary>
    public string LibraryId { get; set; } = "";
    /// <summary>The provider's stable library UUID, when discovered independently.</summary>
    public string? LibraryUuid { get; set; }
    /// <summary>The source library&apos;s display name.</summary>
    public string LibraryName { get; set; } = "";
    /// <summary>The catalog media kind.</summary>
    public MediaKind Kind { get; set; }
    /// <summary>The display title supplied by the catalog or approved plan.</summary>
    public string Title { get; set; } = "";
    /// <summary>The release year, when reported by a source.</summary>
    public int? Year { get; set; }
    /// <summary>The provider-scoped parent series identifier for an episode.</summary>
    public string? SeriesExternalId { get; set; }
    /// <summary>The parent television series display name.</summary>
    public string? SeriesTitle { get; set; }
    /// <summary>The provider-reported season index, when available.</summary>
    public int? SeasonNumber { get; set; }
    /// <summary>The provider-reported episode index, when available.</summary>
    public int? EpisodeNumber { get; set; }
    /// <summary>A provider-reported multi-episode range end, without inventing missing members.</summary>
    public int? EpisodeEndNumber { get; set; }
    /// <summary>Whether deleting this episode item addresses its complete, unambiguous file set.</summary>
    public bool ItemDeletionVerified { get; set; }
    /// <summary>Genre metadata values; populated values in this group match by OR.</summary>
    public string[] Genres { get; set; } = [];
    /// <summary>Tag metadata values; populated values in this group match by OR.</summary>
    public string[] Tags { get; set; } = [];
    /// <summary>Collection metadata values; populated values in this group match by OR.</summary>
    public string[] Collections { get; set; } = [];
    /// <summary>The provider-reported content certification, when available.</summary>
    public string? ContentRating { get; set; }
    /// <summary>External catalog identities such as TMDB, TVDB and IMDb, scoped by media kind.</summary>
    public Dictionary<string, string> ProviderIds { get; set; } = [];
    /// <summary>The provider's content GUID, retained separately from reusable numeric catalog identifiers.</summary>
    public string? ContentGuid { get; set; }
    /// <summary>Source-reported catalog arrival; it can change after migration and is not viewing evidence.</summary>
    public DateTimeOffset? SourceAddedAt { get; set; }
    /// <summary>The application&apos;s preserved first observation of the source item or logical title.</summary>
    public DateTimeOffset FirstObservedAt { get; set; }
    /// <summary>The application&apos;s most recent complete catalog observation.</summary>
    public DateTimeOffset LastObservedAt { get; set; }
    /// <summary>Whether this item was present in the last complete source catalog.</summary>
    public bool Available { get; set; } = true;
    /// <summary>Provider-reported runtime; optional full-viewing estimates remain separate from measured hours.</summary>
    public double? RuntimeSeconds { get; set; }
    /// <summary>The provider's poster location and image revision, kept private from browser responses.</summary>
    public ArtworkReference? Poster { get; set; }
    /// <summary>The provider season container identity, never inferred from display numbering.</summary>
    public string? SeasonExternalId { get; set; }
    /// <summary>The retained season container poster reference; downloaded only when requested.</summary>
    public ArtworkReference? SeasonPoster { get; set; }
    /// <summary>The locally cached poster, when successfully imported.</summary>
    public CachedImage? PosterImage { get; set; }
    /// <summary>The provider-reported physical file inventory for this source item.</summary>
    public List<MediaFile> Files { get; set; } = [];
}
