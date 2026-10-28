using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

internal sealed class FailingArtworkCache(Exception failure) : IArtworkCache
{
    public Task<(CachedImage? Image, bool Downloaded, string? Warning)> UpdateAsync(string key, Connection connection, ArtworkReference reference, CancellationToken ct) =>
        Task.FromException<(CachedImage?, bool, string?)>(failure);
}
