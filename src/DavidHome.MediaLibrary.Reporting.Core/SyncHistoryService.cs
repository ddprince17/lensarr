using System.Data.Common;
using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Models;
using Microsoft.Extensions.Logging;

namespace DavidHome.MediaLibrary.Reporting.Core;

/// <summary>Records bounded import diagnostics and applies retention without changing library or viewing evidence.</summary>
/// <param name="store">The shared transactional document store.</param>
/// <param name="queries">Paged diagnostic queries and retention operations.</param>
/// <param name="runtime">Validated runtime retention and demo configuration.</param>
/// <param name="clock">The clock used for run timestamps and expiration.</param>
/// <param name="logger">Credential-safe diagnostic persistence logging.</param>
/// <param name="secrets">Decrypts configured credentials solely to remove them from diagnostics.</param>
public sealed class SyncHistoryService(IReportingStore store, ISyncHistoryStore queries, ReportingRuntime runtime, TimeProvider clock,
    ILogger<SyncHistoryService> logger, ISecretProtector secrets)
{
    private readonly IReportingStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly ISyncHistoryStore _queries = queries ?? throw new ArgumentNullException(nameof(queries));
    private readonly ReportingRuntime _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
    private readonly TimeProvider _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    private readonly ILogger<SyncHistoryService> _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    private readonly ISecretProtector _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));

    /// <summary>The oldest queue timestamp visible within the configured diagnostic retention window.</summary>
    public DateTimeOffset Cutoff => _clock.GetUtcNow().AddDays(-_runtime.SyncHistoryRetentionDays);

    /// <summary>Deletes expired import diagnostics while preserving all media, people, playback and audit data.</summary>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>The number of expired diagnostic records removed.</returns>
    public Task<int> PruneAsync(CancellationToken ct) => _queries.PruneAsync(Cutoff, ct);

    /// <summary>Marks unfinished attempts as interrupted after startup, then removes expired diagnostics.</summary>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>A task that completes when recovery and retention finish.</returns>
    public async Task RecoverAsync(CancellationToken ct)
    {
        foreach (var run in await _queries.UnfinishedAsync(ct).ConfigureAwait(false))
        {
            SetInterrupted(run, false, "The application restarted before this import finished.");
            await _store.WriteAsync(run, ct).ConfigureAwait(false);
        }
        await PruneAsync(ct).ConfigureAwait(false);
    }

    internal async Task<SyncRun[]> QueueAsync(IEnumerable<Connection> connections, string actor, string trigger, CancellationToken ct)
    {
        await PruneAsync(ct).ConfigureAwait(false);
        var batchId = Guid.NewGuid().ToString("N");
        var queuedAt = _clock.GetUtcNow();
        var runs = connections.Select(connection => new SyncRun
        {
            BatchId = batchId,
            ConnectionId = connection.Id,
            ConnectionName = connection.Name,
            Kind = connection.Kind,
            Trigger = trigger,
            RequestedBy = actor,
            QueuedAt = queuedAt,
            Status = SyncRunStatus.Queued,
            Stage = SyncRunStage.Queued,
            HistoryScope = connection.Kind == ProviderKind.Plex ? connection.LastSuccessfulSync is null || trigger == "full-history" ? "all-retained" : "incremental" : null,
            HistorySince = connection.Kind == ProviderKind.Plex && trigger != "full-history" ? connection.LastSuccessfulSync?.AddDays(-2) : null
        }).ToArray();
        await _store.WriteManyAsync(runs, ct).ConfigureAwait(false);
        return runs;
    }

    internal async Task StageAsync(SyncRun run, SyncRunStage stage, CancellationToken ct)
    {
        run.Status = SyncRunStatus.Running;
        run.StartedAt ??= _clock.GetUtcNow();
        run.Stage = stage;
        await _store.WriteAsync(run, ct).ConfigureAwait(false);
    }

    internal async Task FailAsync(Connection connection, SyncRun run, SyncFailure failure, CancellationToken ct, Exception? exception = null)
    {
        connection.LastAttempt = run.StartedAt;
        connection.Error = failure.Message;
        run.Status = SyncRunStatus.Failed;
        run.FinishedAt = _clock.GetUtcNow();
        run.ErrorCode = failure.Code;
        run.Error = failure.Message;
        run.Remediation = failure.Remediation;
        if (exception is not null)
        {
            CaptureException(connection, run, exception);
        }

        await _store.CommitAsync([ModelJson.Change(connection), ModelJson.Change(run)], ct).ConfigureAwait(false);
    }

    internal void CaptureException(Connection connection, SyncRun run, Exception exception)
    {
        run.TechnicalDetails = SyncDiagnosticFormatter.Format(exception, connection, _secrets);
        // Logging the original exception would bypass credential redaction in its Message/ToString().
        _logger.LogWarning("Import {SyncRunId} for {Provider} failed at {SyncStage} ({ErrorCode}). {TechnicalDetails}",
            run.Id, run.Kind, run.Stage, run.ErrorCode, run.TechnicalDetails);
    }

    internal async Task FinishBatchAsync(SyncRun[] runs, bool completed, bool cancelled)
    {
        foreach (var run in runs.Where(run => run.Status is SyncRunStatus.Queued or SyncRunStatus.Running ||
            !completed && run.Status == SyncRunStatus.Succeeded))
        {
            SetInterrupted(run, cancelled, run.Status == SyncRunStatus.Succeeded
                ? "Source data was imported, but the batch stopped before the reporting refresh completed."
                : cancelled ? "The application stopped or the caller cancelled this import." : "The import batch stopped before this connection finished.");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                await _store.WriteAsync(run, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is DbException or IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                // Preserve the import failure already propagating. Startup recovery handles an unfinished record.
                _logger.LogWarning("Interrupted import status could not be saved ({ExceptionType}).", ex.GetType().Name);
            }
        }
    }

    private void SetInterrupted(SyncRun run, bool cancelled, string message)
    {
        run.Status = cancelled ? SyncRunStatus.Cancelled : SyncRunStatus.Interrupted;
        run.FinishedAt = _clock.GetUtcNow();
        run.ErrorCode = cancelled ? "cancelled" : "interrupted";
        run.Error = message;
        run.Remediation = run.Stage == SyncRunStage.Saving
            ? ["Check that the application data volume is writable and has free space.", "Inspect application logs and retry this connection. Previously committed library data is preserved."]
            : ["Inspect application logs and retry this connection. Previously committed library data is preserved."];
    }
}
