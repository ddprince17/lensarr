using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Contracts;

/// <summary>Queries and expires import diagnostics without loading the complete history into memory.</summary>
public interface ISyncHistoryStore
{
    /// <summary>Reads a filtered page within the configured retention window.</summary>
    /// <param name="connectionId">An optional connection filter.</param>
    /// <param name="status">An optional outcome filter.</param>
    /// <param name="page">The one-based page number.</param>
    /// <param name="pageSize">The maximum number of results.</param>
    /// <param name="notBefore">The oldest retained queue timestamp.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>The matching page and total count.</returns>
    Task<PagedResult<SyncRun>> ReadPageAsync(string? connectionId, SyncRunStatus? status, int page, int pageSize, DateTimeOffset notBefore, CancellationToken ct);

    /// <summary>Reads only the latest retained attempt for each connection.</summary>
    /// <param name="notBefore">The oldest retained queue timestamp.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>At most one attempt per connection.</returns>
    Task<SyncRun[]> LatestAsync(DateTimeOffset notBefore, CancellationToken ct);

    /// <summary>Reads unfinished attempts for recovery after process interruption.</summary>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>The queued and running attempts.</returns>
    Task<SyncRun[]> UnfinishedAsync(CancellationToken ct);

    /// <summary>Deletes only diagnostic records queued before the retention cutoff.</summary>
    /// <param name="before">The exclusive queue timestamp cutoff.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>The number of deleted diagnostic records.</returns>
    Task<int> PruneAsync(DateTimeOffset before, CancellationToken ct);
}
