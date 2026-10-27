using DavidHome.MediaLibrary.Reporting.Core;

namespace DavidHome.MediaLibrary.Reporting.Security;

/// <summary>Serializes local credential and access changes independently of media imports.</summary>
public sealed class AccountGate : IDisposable
{
    private readonly OperationGate gate = new();

    /// <summary>Acquires the local-account gate without waiting for provider operations.</summary>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>An idempotently disposable lease that releases the gate.</returns>
    public Task<IDisposable> EnterAsync(CancellationToken ct = default) => gate.EnterAsync(ct);

    /// <summary>Releases the synchronization resources owned by this gate.</summary>
    public void Dispose() => gate.Dispose();
}
