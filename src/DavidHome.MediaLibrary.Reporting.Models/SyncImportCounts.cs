namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>Unique records processed by one import, independent of deduplicated playback statistics.</summary>
public sealed record SyncImportCounts
{
    /// <summary>Movie records processed.</summary>
    public int Movies { get; init; }
    /// <summary>Series records processed.</summary>
    public int Series { get; init; }
    /// <summary>Episode records processed.</summary>
    public int Episodes { get; init; }
    /// <summary>Source item identities first encountered by this connection.</summary>
    public int NewItems { get; init; }
    /// <summary>Previously available items now absent from a complete provider catalog.</summary>
    public int UnavailableItems { get; init; }
    /// <summary>Distinct linked people represented by the imported accounts.</summary>
    public int People { get; init; }
    /// <summary>Canonical people first created by this import.</summary>
    public int NewPeople { get; init; }
    /// <summary>Playback evidence records upserted, including overlapping history already imported.</summary>
    public int PlaybackRecords { get; init; }
    /// <summary>Native provider counters upserted without adding them to playback evidence.</summary>
    public int UsageCounters { get; init; }
    /// <summary>Unique server duration buckets imported without adding aggregate play counts to session history.</summary>
    public int WatchTimeBuckets { get; init; }
    /// <summary>Image payloads downloaded because no cached copy existed or a change was detected.</summary>
    public int ImagesDownloaded { get; init; }
    /// <summary>Cached images retained without downloading their content again.</summary>
    public int ImagesReused { get; init; }
    /// <summary>Optional image refresh failures; library/history import can still succeed.</summary>
    public int ImageFailures { get; init; }
    /// <summary>Media request records upserted.</summary>
    public int Requests { get; init; }
    /// <summary>Community snapshots imported, independent of playback evidence.</summary>
    public int CommunitySnapshots { get; init; }
}
