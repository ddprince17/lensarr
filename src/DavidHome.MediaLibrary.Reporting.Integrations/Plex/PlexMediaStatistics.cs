using System.Text.Json.Serialization;

namespace DavidHome.MediaLibrary.Reporting.Integrations.Plex;

/// <summary>The Plex media-statistics container, without bandwidth, resource or play-history records.</summary>
[JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
internal sealed record PlexMediaStatistics
{
    /// <summary>The provider container size, if supplied.</summary>
    public int? Size { get; init; }
    /// <summary>The complete row count when the provider explicitly paginates the statistics.</summary>
    public int? TotalSize { get; init; }
    /// <summary>Server duration buckets, separate from native session metadata.</summary>
    public PlexMediaStatistic[]? StatisticsMedia { get; init; }
    /// <summary>Optional display names for accounts referenced by the duration buckets.</summary>
    public PlexStatisticsAccount[]? Account { get; init; }
}
