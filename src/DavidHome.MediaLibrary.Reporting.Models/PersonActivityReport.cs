namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>A person's period summary, paged playback evidence and source explanations.</summary>
public sealed record PersonActivityReport
{
    /// <summary>The canonical person's summary after source precedence.</summary>
    public PersonMetrics Person { get; init; } = new();
    /// <summary>Selected playback evidence, newest first, with no mutable counters expanded into watches.</summary>
    public PagedResult<PersonWatchActivity> Activity { get; init; } = new([], 0, 1, 20);
    /// <summary>Media-server contributions, including their associated history providers.</summary>
    public PersonActivitySource[] Sources { get; init; } = [];
    /// <summary>All retained Seerr requests per linked connection, separate from playback statistics.</summary>
    public IReadOnlyDictionary<string, int> RequestCounts { get; init; } = new Dictionary<string, int>();
}
