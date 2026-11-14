namespace DavidHome.Lensarr.Models;

/// <summary>The active import operation phase, including work after individual provider commits.</summary>
public enum SyncPhase
{
    /// <summary>Registering diagnostic attempts.</summary>
    Queuing,
    /// <summary>Reading provider inventory and history.</summary>
    Reading,
    /// <summary>Importing optional images.</summary>
    Artwork,
    /// <summary>Preparing canonical changes.</summary>
    Preparing,
    /// <summary>Persisting a provider snapshot and its reporting indexes.</summary>
    Saving,
    /// <summary>Reconciling reviewed and imported people.</summary>
    ReconcilingPeople,
    /// <summary>Reconciling stable content identities and their indexes.</summary>
    ReconcilingCatalog,
    /// <summary>Recording final batch readiness and diagnostics.</summary>
    Finalizing
}
