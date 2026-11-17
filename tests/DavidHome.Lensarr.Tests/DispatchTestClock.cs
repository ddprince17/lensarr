namespace DavidHome.Lensarr.Tests;

internal sealed class DispatchTestClock(DateTimeOffset now) : TimeProvider
{
    private readonly object sync = new();
    private readonly List<DispatchTestTimer> timers = [];
    private TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal DateTimeOffset Now { get; private set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new DispatchTestTimer(this, callback, state);
        timer.Change(dueTime, period);
        return timer;
    }

    internal void Schedule(DispatchTestTimer timer, TimeSpan dueTime, TimeSpan period)
    {
        lock (sync)
        {
            timer.DueAt = dueTime == Timeout.InfiniteTimeSpan ? null : Now + dueTime;
            timer.Period = period;
            if (!timers.Contains(timer))
            {
                timers.Add(timer);
            }
            var previous = changed;
            changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            previous.TrySetResult();
        }
    }

    internal async Task<DispatchTestTimer> ScheduledAsync(TimeSpan delay)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (true)
        {
            Task next;
            lock (sync)
            {
                var timer = timers.FirstOrDefault(timer => timer.DueAt == Now + delay);
                if (timer is not null)
                {
                    return timer;
                }
                next = changed.Task;
            }
            await next.WaitAsync(timeout.Token);
        }
    }

    internal void Fire(DispatchTestTimer timer)
    {
        lock (sync)
        {
            Now = timer.DueAt ?? throw new InvalidOperationException("Choose an active synthetic timer.");
            timer.DueAt = timer.Period == Timeout.InfiniteTimeSpan ? null : Now + timer.Period;
        }
        timer.Invoke();
    }
}
