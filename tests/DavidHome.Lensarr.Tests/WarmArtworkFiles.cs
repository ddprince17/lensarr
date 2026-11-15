using System.Collections.Concurrent;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

internal sealed class WarmArtworkFiles : IArtworkFiles
{
    private readonly ConcurrentDictionary<string, ArtworkCacheEntry> entries = new();
    private int reads;
    internal int Reads => Volatile.Read(ref reads);

    internal CachedImage Add(string key, Connection connection, ArtworkReference reference)
    {
        var image = new CachedImage(key, Identity.For("warm", key));
        entries[key] = new ArtworkCacheEntry
        {
            Image = image,
            Url = new Uri(new Uri(connection.BaseUrl.TrimEnd('/') + "/"), reference.Url).AbsoluteUri,
            Revision = reference.Revision,
            ContentType = "image/png",
            DownloadedAt = DateTimeOffset.UtcNow.AddDays(-1)
        };
        return image;
    }

    public Task<ArtworkCacheEntry?> ReadAsync(string key, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Interlocked.Increment(ref reads);
        return Task.FromResult(entries.GetValueOrDefault(key));
    }

    public Task SaveAsync(ArtworkCacheEntry entry, byte[]? bytes, CancellationToken ct) =>
        throw new InvalidOperationException("A warm versioned image must not be rewritten.");

    public Task<(ArtworkCacheEntry Entry, Stream Content)?> OpenAsync(string key, CancellationToken ct) =>
        Task.FromResult<(ArtworkCacheEntry Entry, Stream Content)?>(null);
}
