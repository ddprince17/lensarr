using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Contracts;

/// <summary>Persistent local image files and their provider validation metadata.</summary>
public interface IArtworkFiles
{
    /// <summary>Reads metadata only when both it and the cached image exist.</summary>
    /// <param name="key">The stable cache key.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>Cached metadata or null when the image has not been downloaded.</returns>
    Task<ArtworkCacheEntry?> ReadAsync(string key, CancellationToken ct);
    /// <summary>Atomically replaces an image and records its validation metadata.</summary>
    /// <param name="entry">The new image metadata.</param>
    /// <param name="bytes">Validated raster image content, or null to update metadata alone.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>A task completing after the cache is persisted.</returns>
    Task SaveAsync(ArtworkCacheEntry entry, byte[]? bytes, CancellationToken ct);
    /// <summary>Opens a cached image without contacting its provider.</summary>
    /// <param name="key">The stable cache key.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>Metadata and an owned readable stream, or null when no image exists.</returns>
    Task<(ArtworkCacheEntry Entry, Stream Content)?> OpenAsync(string key, CancellationToken ct);
}
