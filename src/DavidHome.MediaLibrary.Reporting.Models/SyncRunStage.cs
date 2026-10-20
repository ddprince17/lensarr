namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>The last recorded stage of a connection import.</summary>
public enum SyncRunStage
{
    /// <summary>Waiting to start.</summary>
    Queued,
    /// <summary>Reading and normalizing the provider response.</summary>
    Reading,
    /// <summary>Reconciling imported identities and preparing a transaction.</summary>
    Preparing,
    /// <summary>Refreshing optional cached posters and account images.</summary>
    Artwork,
    /// <summary>Committing the complete snapshot.</summary>
    Saving,
    /// <summary>The import completed.</summary>
    Completed
}
