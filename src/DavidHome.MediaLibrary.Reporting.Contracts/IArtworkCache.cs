using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Contracts;

/// <summary>Imports provider artwork using API revisions and conditional HTTP validation.</summary>
public interface IArtworkCache
{
    /// <summary>Downloads only new or changed image content, retaining cached images after an optional provider failure.</summary>
    /// <param name="key">The stable cache key scoped to the source item or account.</param>
    /// <param name="connection">The configured provider and its protected credential.</param>
    /// <param name="reference">The provider image location and optional revision.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>The local image, whether bytes were downloaded, and an optional diagnostic warning.</returns>
    Task<(CachedImage? Image, bool Downloaded, string? Warning)> UpdateAsync(string key, Connection connection, ArtworkReference reference, CancellationToken ct);
}
