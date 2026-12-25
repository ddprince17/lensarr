using System.Threading.Channels;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Extensions.DependencyInjection;

namespace DavidHome.Lensarr.Operations;

/// <summary>A bounded sequential worker for imports, observations and explicitly queued work.</summary>
/// <param name="store">Transactional application document persistence.</param>
/// <param name="scopes">Creates fresh service scopes for deferred work and periodic provider operations.</param>
/// <param name="logger">Structured, credential-safe operation logging.</param>
/// <param name="diagnostics">Removes saved credentials before logging background failures.</param>
/// <param name="startup">Closes every operation until preparation and ordered recovery finish.</param>
public sealed class BackgroundOperations(IReportingStore store, IServiceScopeFactory scopes, ILogger<BackgroundOperations> logger, IExceptionDiagnostics diagnostics, StartupState startup)
    : BackgroundService
{
    private readonly IExceptionDiagnostics _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
    private readonly IReportingStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly IServiceScopeFactory _scopes = scopes ?? throw new ArgumentNullException(nameof(scopes));
    private readonly ILogger<BackgroundOperations> _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    private readonly Channel<Func<IServiceProvider, CancellationToken, Task>> queue =
        Channel.CreateBounded<Func<IServiceProvider, CancellationToken, Task>>(8);
    private readonly WorkerWakeup wakeup = new();

    internal void CheckDeadline(CleanupBatch batch)
    {
        if (batch.Status == BatchStatus.Waiting && batch.NoticeDays == 0)
        {
            wakeup.Notify();
        }
    }

    /// <summary>A user-safe description of the most recent queued operation failure.</summary>
    public string? LastError { get; private set; }
    /// <summary>Whether a synchronization or background worker operation is currently running.</summary>
    public bool Running { get; private set; }

    /// <summary>Adds explicitly requested deferred work to the bounded application operation queue.</summary>
    /// <param name="operation">Deferred work resolving services from the supplied operation scope and capturing only input values.</param>
    public void Enqueue(Func<IServiceProvider, CancellationToken, Task> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        if (!startup.Snapshot.Ready)
        {
            throw new ReportingException("Lensarr preparation must finish before operations can be queued.", 503);
        }
        if (!queue.Writer.TryWrite(operation))
        {
            throw new ReportingException("The operation queue is full. Wait for current operations to finish.", 429);
        }
        wakeup.Notify();
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            if (!await startup.WaitAsync(stoppingToken))
            {
                return;
            }
        }
        catch (OperationCanceledException exception) when (stoppingToken.IsCancellationRequested)
        {
            _logger.LogDebug(await _diagnostics.SanitizeAsync(exception, stoppingToken), "Background operations stopped while waiting for application preparation.");
            return;
        }
        var nextSync = DateTimeOffset.UtcNow;
        var nextSample = DateTimeOffset.UtcNow;
        var nextPrune = DateTimeOffset.UtcNow.AddHours(1);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                Running = true;
                await using var scope = _scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<CleanupLifecycleService>().ProcessAsync(stoppingToken);
                if (DateTimeOffset.UtcNow >= nextPrune)
                {
                    await scope.ServiceProvider.GetRequiredService<SyncHistoryService>().PruneAsync(stoppingToken);
                    nextPrune = DateTimeOffset.UtcNow.AddHours(1);
                }
                if (queue.Reader.TryRead(out var operation))
                {
                    await operation(scope.ServiceProvider, stoppingToken);
                    LastError = null;
                }
                if (DateTimeOffset.UtcNow >= nextSync)
                {
                    await scope.ServiceProvider.GetRequiredService<SyncService>().RefreshAsync(stoppingToken);
                    var settings = await _store.ReadAsync<AppSettings>("settings", stoppingToken) ?? new();
                    nextSync = DateTimeOffset.UtcNow.AddMinutes(settings.SyncMinutes);
                }
                if (DateTimeOffset.UtcNow >= nextSample)
                {
                    await scope.ServiceProvider.GetRequiredService<SyncService>().SampleAsync(stoppingToken);
                    nextSample = DateTimeOffset.UtcNow.AddSeconds(30);
                }
            }
            catch (OperationCanceledException exception) when (stoppingToken.IsCancellationRequested)
            {
                _logger.LogDebug(await _diagnostics.SanitizeAsync(exception), "Background worker stopped during application shutdown.");
                break;
            }
            catch (Exception ex)
            {
                // Isolate a failed work item at the host boundary without replaying it.
                LastError = ex is ReportingException ? ex.Message : "A background operation failed. Inspect connection health and audit records.";
                _logger.LogError(await _diagnostics.SanitizeAsync(ex), "Background operation failed.");
            }
            finally
            {
                Running = false;
            }
            try
            {
                if (!queue.Reader.TryPeek(out _))
                {
                    await wakeup.WaitAsync(TimeProvider.System, stoppingToken);
                }
            }
            catch (OperationCanceledException exception) when (stoppingToken.IsCancellationRequested)
            {
                _logger.LogDebug(await _diagnostics.SanitizeAsync(exception), "Background worker stopped during application shutdown.");
                break;
            }
        }
    }
}
