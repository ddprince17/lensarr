namespace DavidHome.Lensarr.Operations;

/// <summary>Wakes one sequential worker for new work while retaining the periodic recovery check.</summary>
internal sealed class WorkerWakeup
{
    private TaskCompletionSource pending = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // A request during processing must wake the next wait. Multiple requests can share a
    // wakeup because the actual work is held in the durable store or the operation channel.
    internal void Notify() => Volatile.Read(ref pending).TrySetResult();

    internal async Task WaitAsync(TimeProvider clock, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var current = Volatile.Read(ref pending);
        if (!current.Task.IsCompleted)
        {
            using var timer = clock.CreateTimer(static state => ((TaskCompletionSource)state!).TrySetResult(),
                current, TimeSpan.FromSeconds(2), Timeout.InfiniteTimeSpan);
            await current.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        Interlocked.Exchange(ref pending, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
    }
}
