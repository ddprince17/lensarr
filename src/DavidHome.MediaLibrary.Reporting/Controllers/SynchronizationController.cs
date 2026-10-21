using Asp.Versioning;
using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;
using DavidHome.MediaLibrary.Reporting.Operations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.MediaLibrary.Reporting.Controllers;

/// <summary>Administrator-only import activity, retained diagnostics and explicit retry routes.</summary>
/// <param name="operations">The bounded background operation queue.</param>
/// <param name="store">Transactional application documents.</param>
/// <param name="queries">Paged diagnostic queries.</param>
/// <param name="history">The current retention window and diagnostic lifecycle.</param>
/// <param name="runtime">Validated runtime retention and demo settings.</param>
/// <param name="status">Shared queued and active synchronization state.</param>
/// <param name="reporting">Bounded cursor reporting queries.</param>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/sync")]
[Authorize(Policy = "admin")]
public sealed class SynchronizationController(BackgroundOperations operations, IReportingStore store, ISyncHistoryStore queries,
    SyncHistoryService history, ReportingRuntime runtime, SyncStatus status, IReportingQueries reporting) : ReportingControllerBase
{
    private readonly BackgroundOperations _operations = operations ?? throw new ArgumentNullException(nameof(operations));
    private readonly IReportingStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly ISyncHistoryStore _queries = queries ?? throw new ArgumentNullException(nameof(queries));
    private readonly SyncHistoryService _history = history ?? throw new ArgumentNullException(nameof(history));
    private readonly ReportingRuntime _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
    private readonly SyncStatus _status = status ?? throw new ArgumentNullException(nameof(status));

    /// <summary>Lists current connection health and a filtered page of retained import attempts.</summary>
    /// <param name="connectionId">An optional connection filter for the history table.</param>
    /// <param name="status">An optional import outcome filter.</param>
    /// <param name="request">The bounded page size and cursor.</param>
    /// <param name="ct">Cancellation requested by the HTTP client.</param>
    /// <returns>Per-connection latest results and a bounded page of diagnostic summaries.</returns>
    [HttpGet]
    public async Task<IActionResult> ListAsync([FromQuery] string? connectionId, [FromQuery] SyncRunStatus? status,
        [FromQuery] ListingRequest request, CancellationToken ct = default)
    {
        if (status.HasValue && !Enum.IsDefined(status.Value) || connectionId?.Length > 100)
        {
            throw new ReportingException("Invalid sync history filters or page size.");
        }
        var latest = (await _queries.LatestAsync(_history.Cutoff, ct)).ToDictionary(run => run.ConnectionId);
        var connections = await _store.ReadAllAsync<Connection>(ct);
        var result = await reporting.SyncHistoryAsync(string.IsNullOrWhiteSpace(connectionId) ? null : connectionId, status, request, _history.Cutoff, ct);
        return Ok(new
        {
            running = _status.Running,
            queued = _status.Queued,
            _status.ActiveConnectionId,
            _status.AllConnectionsQueued,
            _status.QueuedConnectionIds,
            retentionDays = _runtime.SyncHistoryRetentionDays,
            connections = connections.Select(connection => new
            {
                connection.Id,
                connection.Name,
                connection.Kind,
                connection.Enabled,
                connection.LastSuccessfulSync,
                connection.Error,
                lastRun = latest.TryGetValue(connection.Id, out var run) ? Summary(run) : null
            }),
            history = result with
            {
                Items = [.. result.Items.Select(Summary)]
            }
        });
    }

    /// <summary>Reads one retained attempt, including bounded title and people previews.</summary>
    /// <param name="id">The diagnostic record identifier.</param>
    /// <param name="ct">Cancellation requested by the HTTP client.</param>
    /// <returns>The diagnostic record without provider credential, email or file-path fields.</returns>
    [HttpGet("runs/{id}")]
    public async Task<IActionResult> DetailAsync([FromRoute] string id, CancellationToken ct)
    {
        var run = await _store.ReadAsync<SyncRun>(id, ct);
        return run is null || run.QueuedAt < _history.Cutoff ? NotFound() : Ok(run);
    }

    /// <summary>Queues all enabled connections using a fresh background operation scope.</summary>
    /// <returns>An accepted response; progress is available from this controller's GET route.</returns>
    [HttpPost]
    public IActionResult Queue() => QueueCore(null);

    /// <summary>Retries one enabled connection using the same import safeguards and history.</summary>
    /// <param name="id">The configured connection identifier.</param>
    /// <param name="ct">Cancellation requested by the HTTP client.</param>
    /// <param name="fullHistory">Requests all retained Plex history, preserving existing records and the last successful cursor on failure.</param>
    /// <returns>An accepted response for an enabled connection.</returns>
    [HttpPost("{id}")]
    public async Task<IActionResult> QueueConnectionAsync([FromRoute] string id, [FromQuery] bool fullHistory = false, CancellationToken ct = default)
    {
        var connection = await _store.ReadAsync<Connection>(id, ct) ?? throw new ReportingException("Connection not found.", 404);
        if (!connection.Enabled)
        {
            throw new ReportingException("Enable this connection before importing it.");
        }
        if (fullHistory && connection.Kind != ProviderKind.Plex)
        {
            throw new ReportingException("A full-history rescan is available for Plex connections.");
        }
        return QueueCore(id, fullHistory);
    }

    private IActionResult QueueCore(string? connectionId, bool fullHistory = false)
    {
        var actor = Actor;
        var queueId = _status.RegisterQueued(connectionId);
        try
        {
            _operations.Enqueue(async (services, token) =>
            {
                try
                {
                    var sync = services.GetRequiredService<SyncService>();
                    if (connectionId is null)
                    {
                        await sync.RefreshAsync(token, actor, "manual", queueId);
                    }
                    else
                    {
                        await sync.RefreshConnectionAsync(connectionId, actor, token, fullHistory, queueId);
                    }
                }
                finally
                {
                    services.GetRequiredService<SyncStatus>().ForgetQueued(queueId);
                }
            });
        }
        catch (ReportingException)
        {
            _status.ForgetQueued(queueId);
            throw;
        }
        return Accepted();
    }

    private static SyncRun Summary(SyncRun run) => run with { Titles = [], People = [], TechnicalDetails = null };
}
