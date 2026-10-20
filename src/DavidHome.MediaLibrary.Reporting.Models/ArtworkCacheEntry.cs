namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>Persistent cache metadata used to avoid downloading unchanged provider images.</summary>
public sealed record ArtworkCacheEntry
{
    /// <summary>The local image identity and content version.</summary>
    public required CachedImage Image { get; init; }
    /// <summary>The private provider location used for this image.</summary>
    public required string Url { get; init; }
    /// <summary>The last imported image-specific provider revision, when available.</summary>
    public string? Revision { get; init; }
    /// <summary>The provider's HTTP entity tag, retained verbatim for conditional requests.</summary>
    public string? EntityTag { get; init; }
    /// <summary>The provider's HTTP modification date, when supplied.</summary>
    public DateTimeOffset? LastModified { get; init; }
    /// <summary>The verified raster image MIME type served by the application.</summary>
    public required string ContentType { get; init; }
    /// <summary>When the cached bytes were last replaced.</summary>
    public DateTimeOffset DownloadedAt { get; init; }
}
