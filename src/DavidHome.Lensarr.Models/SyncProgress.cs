namespace DavidHome.Lensarr.Models;

/// <summary>A credential-free snapshot of actual import work and process-monotonic elapsed time.</summary>
public sealed record SyncProgress
{
    /// <summary>The current operation phase.</summary>
    public required SyncPhase Phase { get; init; }
    /// <summary>Elapsed connection time, or batch time during reconciliation.</summary>
    public double ElapsedMilliseconds { get; init; }
    /// <summary>Time spent in the current phase.</summary>
    public double PhaseElapsedMilliseconds { get; init; }
    /// <summary>When actual work last advanced; polling does not update this timestamp.</summary>
    public DateTimeOffset LastProgressAt { get; init; }
    /// <summary>Monotonic time since actual work last advanced.</summary>
    public double LastProgressAgoMilliseconds { get; init; }
    /// <summary>Provider catalog entries fully processed.</summary>
    public long CatalogRowsRead { get; init; }
    /// <summary>Provider user-data entries fully processed.</summary>
    public long CounterRowsRead { get; init; }
    /// <summary>Provider item pages fully processed.</summary>
    public long PagesRead { get; init; }
    /// <summary>Media records prepared for the snapshot, when available.</summary>
    public int? MediaPrepared { get; init; }
    /// <summary>Counter records prepared for the snapshot, when available.</summary>
    public int? CountersPrepared { get; init; }
    /// <summary>Artwork entries checked, including recoverable failures.</summary>
    public int ImagesProcessed { get; init; }
    /// <summary>Known artwork workload, when available.</summary>
    public int? ImagesTotal { get; init; }
    /// <summary>Records inspected or written in the pending atomic save.</summary>
    public int RecordsProcessed { get; init; }
    /// <summary>Known record workload for the pending save.</summary>
    public int? RecordsTotal { get; init; }
}
