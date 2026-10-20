namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>The lifecycle of one connection's import attempt.</summary>
public enum SyncRunStatus
{
    /// <summary>The connection is waiting for an earlier import in this batch.</summary>
    Queued,
    /// <summary>The provider is being read or its data is being prepared or committed.</summary>
    Running,
    /// <summary>The complete provider snapshot was committed successfully.</summary>
    Succeeded,
    /// <summary>A known provider or identity failure prevented the import.</summary>
    Failed,
    /// <summary>The import did not finish, including after an application restart.</summary>
    Interrupted,
    /// <summary>Application shutdown or caller cancellation stopped the import.</summary>
    Cancelled
}
