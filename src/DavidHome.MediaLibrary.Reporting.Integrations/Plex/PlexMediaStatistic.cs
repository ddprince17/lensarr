using System.Text.Json.Serialization;

namespace DavidHome.MediaLibrary.Reporting.Integrations.Plex;

/// <summary>One Plex statistics/media bucket; duration is viewing seconds, unlike metadata runtime milliseconds.</summary>
[JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
internal sealed record PlexMediaStatistic
{
    /// <summary>The Plex-local account identifier, or a verified cloud owner alias.</summary>
    public long? AccountId { get; init; }
    /// <summary>The playback device identifier, distinguishing simultaneous independent viewing.</summary>
    public long? DeviceId { get; init; }
    /// <summary>The bucket timestamp in Unix seconds.</summary>
    public long? At { get; init; }
    /// <summary>The aggregation resolution; zero denotes yearly buckets.</summary>
    public int? Timespan { get; init; }
    /// <summary>The Plex metadata kind: one is movie, four is episode.</summary>
    public int? MetadataType { get; init; }
    /// <summary>Viewing duration in seconds, independent of media runtime and watch counts.</summary>
    public long? Duration { get; init; }
}
