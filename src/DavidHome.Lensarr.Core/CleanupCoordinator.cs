using System.Collections.Concurrent;

namespace DavidHome.Lensarr.Core;

/// <summary>Serializes cancellation acceptance and side-effect claims, never provider calls.</summary>
public sealed class CleanupCoordinator : IDisposable
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> gates = new();

    /// <summary>Acquires the short coordinator for one cleanup plan.</summary>
    public async Task<IDisposable> EnterAsync(string batchId, CancellationToken ct)
    {
        var gate = gates.GetOrAdd(batchId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        return new OperationLease(gate);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var gate in gates.Values)
        {
            gate.Dispose();
        }
    }
}
