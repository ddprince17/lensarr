namespace DavidHome.Lensarr.Models;

/// <summary>The active import operation phase, including work after individual provider commits.</summary>
public enum SyncPhase
{
    /// <summary>Registering diagnostic attempts.</summary>
    Queuing,
    /// <summary>Reading provider inventory and history.</summary>
    Reading,
    /// <summary>Reading catalog pages and library metadata.</summary>
    ReadingCatalog,
    /// <summary>Reading per-user native counters.</summary>
    ReadingCounters,
    /// <summary>Reading optional detailed playback history.</summary>
    ReadingHistory,
    /// <summary>Reading native activity history.</summary>
    ReadingActivity,
    /// <summary>Importing optional images.</summary>
    Artwork,
    /// <summary>Preparing canonical changes.</summary>
    Preparing,
    /// <summary>Persisting a provider snapshot and its reporting indexes.</summary>
    Saving,
    /// <summary>Waiting for serialized persistence ownership.</summary>
    WaitingToSave,
    /// <summary>Updating derived reporting indexes.</summary>
    UpdatingReports,
    /// <summary>Finishing the durable snapshot save.</summary>
    Committing,
    /// <summary>Reconciling reviewed and imported people.</summary>
    ReconcilingPeople,
    /// <summary>Reconciling stable content identities and their indexes.</summary>
    ReconcilingCatalog,
    /// <summary>Recording final batch readiness and diagnostics.</summary>
    Finalizing
}
