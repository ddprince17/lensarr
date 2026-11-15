namespace DavidHome.Lensarr.Tests;

internal sealed class SyncProgressClock : TimeProvider
{
    internal DateTimeOffset Utc { get; set; } = DateTimeOffset.Parse("2026-11-14T23:00:00Z");
    internal long Seconds { get; set; }
    public override long TimestampFrequency => 1;
    public override long GetTimestamp() => Seconds;
    public override DateTimeOffset GetUtcNow() => Utc;
}
