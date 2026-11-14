using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace DavidHome.Lensarr.Core;

/// <summary>Measures fixed import lifecycle stages without logging provider payloads.</summary>
internal sealed class SyncStageTimer(ILogger<SyncService> logger, string stage, string batchId, string? connectionId = null) : IDisposable
{
    private readonly Stopwatch elapsed = Stopwatch.StartNew();
    private bool disposed;

    internal double ElapsedMilliseconds => elapsed.Elapsed.TotalMilliseconds;
    internal void Pause() => elapsed.Stop();
    internal void Resume() => elapsed.Start();

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }
        disposed = true;
        elapsed.Stop();
        logger.LogInformation("Import stage {SyncStage} ended after {ElapsedMilliseconds} ms for batch {BatchId}, connection {ConnectionId}.",
            stage, elapsed.Elapsed.TotalMilliseconds, batchId, connectionId);
    }
}
