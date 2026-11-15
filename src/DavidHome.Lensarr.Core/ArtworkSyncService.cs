using System.Text.Json;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;
using Microsoft.Extensions.Logging;

namespace DavidHome.Lensarr.Core;

/// <summary>Imports optional posters and avatars with bounded concurrency without making artwork a prerequisite for library sync.</summary>
/// <param name="cache">The conditional provider image cache.</param>
/// <param name="logger">Reports optional provider failures with their exception details.</param>
/// <param name="diagnostics">Removes provider credentials before logging.</param>
public sealed class ArtworkSyncService(IArtworkCache cache, ILogger<ArtworkSyncService> logger, IExceptionDiagnostics diagnostics)
{
    private readonly ILogger<ArtworkSyncService> _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    private readonly IExceptionDiagnostics _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
    private readonly IArtworkCache _cache = cache ?? throw new ArgumentNullException(nameof(cache));

    /// <summary>Updates image references while preserving cached images after expected optional failures.</summary>
    /// <param name="connection">The provider connection being synchronized.</param>
    /// <param name="items">Imported root media items and episodes.</param>
    /// <param name="users">Imported provider identities, including invited users.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <param name="progress">Completed artwork attempts and the known workload, without image locations.</param>
    /// <returns>Downloaded/reused image counts, failures and bounded diagnostic notes.</returns>
    public async Task<(int Downloaded, int Reused, int Failed, string[] Warnings)> ImportAsync(Connection connection,
        IEnumerable<SourceItem> items, IEnumerable<ExternalUser> users, CancellationToken ct, Action<int, int>? progress = null)
    {
        var work = items.Where(item => item.Kind != MediaKind.Episode && item.Poster is not null)
            .Select(item => (Key: Identity.For("poster", item.Id), Reference: item.Poster!, Fallback: item.PosterImage,
                Apply: (Action<CachedImage?>)(image => item.PosterImage = image)))
            .Concat(users.Where(user => user.Avatar is not null).Select(user =>
                (Key: Identity.For("avatar", user.Id), Reference: user.Avatar!, Fallback: user.AvatarImage,
                    Apply: (Action<CachedImage?>)(image => user.AvatarImage = image)))).DistinctBy(entry => entry.Key).ToArray();
        var downloaded = 0;
        var reused = 0;
        var failed = 0;
        var processed = 0;
        progress?.Invoke(processed, work.Length);
        await Parallel.ForEachAsync(work, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (entry, token) =>
        {
            try
            {
                var result = await _cache.UpdateAsync(entry.Key, connection, entry.Reference, token).ConfigureAwait(false);
                entry.Apply(result.Image);
                if (result.Downloaded)
                {
                    Interlocked.Increment(ref downloaded);
                }
                else if (result.Image is not null)
                {
                    Interlocked.Increment(ref reused);
                }

                if (result.Warning is not null)
                {
                    Interlocked.Increment(ref failed);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ReportingException or HttpRequestException ||
                error is OperationCanceledException && !token.IsCancellationRequested)
            {
                _logger.LogWarning(_diagnostics.Sanitize(error, connection), "Artwork {ArtworkKey} could not be imported for connection {ConnectionId}; the previous image is retained.", entry.Key, connection.Id);
                entry.Apply(entry.Fallback);
                Interlocked.Increment(ref failed);
            }
            progress?.Invoke(Interlocked.Increment(ref processed), work.Length);
        }).ConfigureAwait(false);
        return (downloaded, reused, failed, failed > 0 ? [$"{failed} artwork images could not be refreshed. Cached images or initials are used; check provider image access and the artwork data directory."] : []);
    }
}
