namespace DavidHome.Lensarr.Core;

/// <summary>Offers local UI wakeups after committed canonical changes; authorization always rereads durable state.</summary>
public sealed class NoticeChangeSignal
{
    private readonly object _sync = new();
    private long _version;
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The latest local notification generation.</summary>
    public long Version
    {
        get
        {
            lock (_sync)
            {
                return _version;
            }
        }
    }

    /// <summary>Waits for a later local generation; callers also periodically check canonical state across instances.</summary>
    /// <param name="version">The observed generation.</param>
    /// <returns>The shared generation task.</returns>
    public Task ChangedAsync(long version)
    {
        lock (_sync)
        {
            return version != _version ? Task.CompletedTask : _changed.Task;
        }
    }

    /// <summary>Signals relevant committed document types, without I/O or store reentry.</summary>
    /// <param name="types">The actually changed canonical document types.</param>
    public void Committed(IEnumerable<string> types)
    {
        if (!types.Any(type => type is "CleanupBatch" or "CleanupCancellation" or "Person" or "SourceItem" or "ContentIdentity" or "Connection"))
        {
            return;
        }
        TaskCompletionSource changed;
        lock (_sync)
        {
            _version++;
            changed = _changed;
            _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        changed.TrySetResult();
    }
}
