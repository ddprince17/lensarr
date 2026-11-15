using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Reports persistence stages inline, avoiding delayed progress after completion.</summary>
internal sealed class SyncWriteProgress(SyncStatus status, string connectionId) : IProgress<StorageWriteProgress>
{
    public void Report(StorageWriteProgress value) => status.ReportStorage(connectionId, value);
}
