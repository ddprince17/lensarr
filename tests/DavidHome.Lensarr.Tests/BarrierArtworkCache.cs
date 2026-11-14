using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

internal sealed class BarrierArtworkCache : IArtworkCache
{
    internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task<(CachedImage? Image, bool Downloaded, string? Warning)> UpdateAsync(string key, Connection connection, ArtworkReference reference, CancellationToken ct)
    {
        Entered.TrySetResult();
        await Release.Task.WaitAsync(ct);
        return (null, false, null);
    }
}
