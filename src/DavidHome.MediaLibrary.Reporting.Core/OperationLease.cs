namespace DavidHome.MediaLibrary.Reporting.Core;

internal sealed class OperationLease(SemaphoreSlim semaphore) : IDisposable
{
    private SemaphoreSlim? _semaphore = semaphore ?? throw new ArgumentNullException(nameof(semaphore));

    /// <summary>Releases resources owned by this application service.</summary>
    public void Dispose() => Interlocked.Exchange(ref _semaphore, null)?.Release();
}
