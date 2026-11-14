namespace DavidHome.Lensarr.Core;

/// <summary>Serializes global operations and account-state preparation, allowing reviewed account changes during import reads.</summary>
public sealed class OperationGate : IDisposable
{
    private readonly SemaphoreSlim semaphore = new(1, 1);
    private readonly SemaphoreSlim accounts = new(1, 1);

    /// <summary>Exclusively acquires both global operation and account-state ownership.</summary>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>An idempotently disposable exclusive lease.</returns>
    public async Task<IDisposable> EnterAsync(CancellationToken ct = default) =>
        await EnterImportAsync(ct).ConfigureAwait(false);

    // Global owners always acquire in this order. Account-only operations never acquire the global semaphore.
    internal async Task<ImportOperationLease> EnterImportAsync(CancellationToken ct)
    {
        await semaphore.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await accounts.WaitAsync(ct).ConfigureAwait(false);
            return new ImportOperationLease(semaphore, accounts);
        }
        catch
        {
            semaphore.Release();
            throw;
        }
    }

    /// <summary>Serializes reviewed account changes with import preparation and all exclusive global operations.</summary>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>A lease whose holder must never acquire the global operation gate.</returns>
    internal async Task<IDisposable> EnterAccountChangeAsync(CancellationToken ct = default)
    {
        await accounts.WaitAsync(ct).ConfigureAwait(false);
        return new OperationLease(accounts);
    }

    /// <summary>Releases resources owned by this application service.</summary>
    public void Dispose()
    {
        semaphore.Dispose();
        accounts.Dispose();
    }
}
