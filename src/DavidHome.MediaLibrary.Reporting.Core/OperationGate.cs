namespace DavidHome.MediaLibrary.Reporting.Core;

/// <summary>Serializes synchronization, observations and changes that affect reviewed deletion.</summary>
public sealed class OperationGate : IDisposable
{
    private readonly SemaphoreSlim semaphore = new(1, 1);

    /// <summary>Acquires the operation gate and returns a lease that must be disposed to release it.</summary>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>An idempotently disposable lease owning one semaphore acquisition.</returns>
    public async Task<IDisposable> EnterAsync(CancellationToken ct = default)
    {
        await semaphore.WaitAsync(ct).ConfigureAwait(false);
        return new OperationLease(semaphore);
    }

    /// <summary>Releases resources owned by this application service.</summary>
    public void Dispose() => semaphore.Dispose();
}
