namespace DavidHome.Lensarr.Models;

/// <summary>The current stage of an atomic document write.</summary>
public enum StorageWriteStage
{
    /// <summary>Waiting for serialized writer ownership.</summary>
    Waiting,
    /// <summary>Processing canonical document replacements.</summary>
    Canonical,
    /// <summary>Updating derived indexes within the transaction.</summary>
    Projection,
    /// <summary>Committing the transaction durably.</summary>
    Commit
}
