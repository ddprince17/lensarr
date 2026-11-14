namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>Bounded counters describing work in one atomic reporting update.</summary>
internal sealed class ReportingProjectionMetrics
{
    internal int Partitions { get; set; }
    internal int RewrittenEvents { get; set; }
    internal int Titles { get; set; }
    internal int GlobalEventRefreshes { get; set; }
    internal int GlobalUsageRefreshes { get; set; }
}
