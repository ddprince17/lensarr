using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

internal sealed class RecordingWriteProgress(Action<StorageWriteProgress>? report = null) : IProgress<StorageWriteProgress>
{
    internal List<StorageWriteProgress> Updates { get; } = [];

    public void Report(StorageWriteProgress value)
    {
        Updates.Add(value);
        report?.Invoke(value);
    }
}
