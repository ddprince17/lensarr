namespace DavidHome.Lensarr.Tests;

internal sealed class RetryCommitTimeProvider(DateTimeOffset now) : TimeProvider
{
    private int reads;
    private DateTimeOffset? boundary;
    public DateTimeOffset Now { get; private set; } = now;

    internal void ExpireOnSecondRead(DateTimeOffset deadline)
    {
        reads = 0;
        boundary = deadline;
    }

    public override DateTimeOffset GetUtcNow()
    {
        if (boundary is { } deadline && ++reads >= 2)
        {
            Now = deadline;
        }
        return Now;
    }
}
