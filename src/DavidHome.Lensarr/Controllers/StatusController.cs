using Asp.Versioning;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Operations;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.Lensarr.Controllers;

/// <summary>Background activity and credential-safe provider synchronization status.</summary>
/// <param name="store">Transactional application document persistence.</param>
/// <param name="operations">The bounded background operation queue.</param>
/// <param name="syncStatus">Shared synchronization activity across scopes.</param>
/// <param name="queries">Efficient access to the latest retained import outcomes.</param>
/// <param name="history">The configured diagnostic retention window.</param>
/// <param name="listings">Server cleanup attention counts.</param>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/status")]
public sealed class StatusController(
    IReportingStore store,
    BackgroundOperations operations,
    SyncStatus syncStatus,
    ISyncHistoryStore queries,
    SyncHistoryService history, IDocumentListing listings) : ReportingControllerBase
{
    private readonly IReportingStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly BackgroundOperations _operations = operations ?? throw new ArgumentNullException(nameof(operations));
    private readonly SyncStatus _syncStatus = syncStatus ?? throw new ArgumentNullException(nameof(syncStatus));
    private readonly ISyncHistoryStore _queries = queries ?? throw new ArgumentNullException(nameof(queries));
    private readonly SyncHistoryService _history = history ?? throw new ArgumentNullException(nameof(history));

    /// <summary>Returns background activity and credential-safe connection health.</summary>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpGet]
    public async Task<IActionResult> StatusAsync(CancellationToken ct)
    {
        var jobs = _operations;
        var connections = await _store.ReadAllAsync<Connection>(ct);
        var failedConnections = IsAdministrator
            ? (await _queries.LatestAsync(_history.Cutoff, ct)).Where(run => run.Status is SyncRunStatus.Failed or SyncRunStatus.Interrupted)
                .Select(run => run.ConnectionId).ToHashSet()
            : [];
        return Ok(new
        {
            cleanupCounts = IsAdministrator ? await listings.CleanupCountsAsync(ct) : null,
            running = jobs.Running || _syncStatus.Running,
            syncRunning = _syncStatus.Running,
            syncQueued = _syncStatus.Queued,
            syncProgress = IsAdministrator ? _syncStatus.Progress : null,
            activeConnection = IsAdministrator ? connections.FirstOrDefault(connection => connection.Id == _syncStatus.ActiveConnectionId)?.Name : null,
            syncFailureCount = IsAdministrator ? connections.Count(connection => connection.Enabled &&
                (connection.Error is not null || failedConnections.Contains(connection.Id))) : 0,
            lastSuccessfulSync = connections.Where(connection => connection.Enabled).Select(connection => connection.LastSuccessfulSync).Max(),
            error = IsAdministrator ? jobs.LastError : null,
            connections = connections.Select(x => new
            {
                x.Id,
                x.Name,
                x.Kind,
                x.Enabled,
                x.LastSuccessfulSync,
                error = IsAdministrator ? x.Error : null
            })
        });
    }
}
