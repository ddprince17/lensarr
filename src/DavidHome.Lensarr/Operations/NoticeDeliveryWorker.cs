using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;

namespace DavidHome.Lensarr.Operations;

/// <summary>Dispatches the durable notice outbox independently of provider import and lifecycle scheduling.</summary>
/// <param name="scopes">Creates a fresh dependency scope for every bounded pass.</param>
/// <param name="startup">The canonical initialization and recovery barrier.</param>
/// <param name="runtime">Host flags; demo mode never submits email.</param>
/// <param name="clock">The injectable scheduling clock.</param>
/// <param name="logger">Safe worker-boundary diagnostics.</param>
/// <param name="diagnostics">Complete credential-safe exception snapshots.</param>
public sealed class NoticeDeliveryWorker(IServiceScopeFactory scopes, StartupState startup, ReportingRuntime runtime,
    TimeProvider clock, ILogger<NoticeDeliveryWorker> logger, IExceptionDiagnostics diagnostics) : BackgroundService
{
    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (runtime.DemoMode)
        {
            return;
        }
        try
        {
            if (!await startup.WaitAsync(stoppingToken).ConfigureAwait(false))
            {
                return;
            }
        }
        catch (OperationCanceledException exception) when (stoppingToken.IsCancellationRequested)
        {
            logger.LogDebug(await diagnostics.SanitizeAsync(exception).ConfigureAwait(false), "Notice dispatcher stopped while waiting for preparation.");
            return;
        }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<ReportService>().SendQueuedAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException exception) when (stoppingToken.IsCancellationRequested)
            {
                logger.LogDebug(await diagnostics.SanitizeAsync(exception).ConfigureAwait(false), "Notice dispatcher stopped during shutdown.");
                break;
            }
            catch (Exception exception)
            {
                logger.LogError(await diagnostics.SanitizeAsync(exception).ConfigureAwait(false), "A notice dispatch pass failed. Durable queued state is retained.");
            }
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), clock, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException exception) when (stoppingToken.IsCancellationRequested)
            {
                logger.LogDebug(await diagnostics.SanitizeAsync(exception).ConfigureAwait(false), "Notice dispatcher polling stopped during shutdown.");
                break;
            }
        }
    }
}
