namespace DavidHome.Lensarr.Core;

/// <summary>Retains global import ownership while yielding account-state ownership only for external reads.</summary>
internal sealed class ImportOperationLease(SemaphoreSlim global, SemaphoreSlim accounts) : IDisposable
{
    private SemaphoreSlim? global = global;
    private bool accountOwned = true;

    internal async Task<T> ReadExternalAsync<T>(Func<Task<T>> read, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(global is null, this);
        if (!accountOwned)
        {
            throw new InvalidOperationException("An external read already owns this import lease.");
        }
        accountOwned = false;
        accounts.Release();
        try
        {
            return await read().ConfigureAwait(false);
        }
        finally
        {
            // Cancellation may stop reacquisition. Dispose releases only ownership actually restored.
            await accounts.WaitAsync(ct).ConfigureAwait(false);
            accountOwned = true;
        }
    }

    /// <summary>Releases only ownership retained by this lease, once.</summary>
    public void Dispose()
    {
        var owned = Interlocked.Exchange(ref global, null);
        if (owned is null)
        {
            return;
        }
        if (accountOwned)
        {
            accountOwned = false;
            accounts.Release();
        }
        owned.Release();
    }
}
