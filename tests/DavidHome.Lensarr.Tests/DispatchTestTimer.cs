namespace DavidHome.Lensarr.Tests;

internal sealed class DispatchTestTimer(DispatchTestClock clock, TimerCallback callback, object? state) : ITimer
{
    internal DateTimeOffset? DueAt { get; set; }
    internal TimeSpan Period { get; set; }
    private bool disposed;

    public bool Change(TimeSpan dueTime, TimeSpan period)
    {
        if (disposed)
        {
            return false;
        }
        clock.Schedule(this, dueTime, period);
        return true;
    }

    internal void Invoke() => callback(state);
    public void Dispose()
    {
        disposed = true;
        DueAt = null;
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
