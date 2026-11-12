using System.Diagnostics;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;

namespace DavidHome.Lensarr.Operations;

/// <summary>Owns preparation as an observed background job while HTTP remains available.</summary>
/// <param name="preparation">The ordered local initialization and recovery operations.</param>
/// <param name="state">The public progress and dependent-operation barrier.</param>
/// <param name="logger">Reports phase boundaries and sanitized failures.</param>
/// <param name="diagnostics">Removes credentials from application-boundary exceptions.</param>
public sealed class ApplicationStartupService(IStartupPreparation preparation, StartupState state,
    ILogger<ApplicationStartupService> logger, IExceptionDiagnostics diagnostics) : BackgroundService
{
    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            var steps = preparation.Steps;
            foreach (var step in steps)
            {
                stoppingToken.ThrowIfCancellationRequested();
                state.Begin(step.Phase, steps.Count);
                logger.LogInformation("Startup preparation {Phase} started ({Step}/{TotalSteps}).", step.Phase, state.Snapshot.CompletedSteps + 1, steps.Count);
                var elapsed = Stopwatch.StartNew();
                await step.Run(stoppingToken);
                stoppingToken.ThrowIfCancellationRequested();
                state.CompleteStep();
                logger.LogInformation("Startup preparation {Phase} completed in {ElapsedMilliseconds} ms.", step.Phase, elapsed.ElapsedMilliseconds);
            }
            state.Finish("ready");
            logger.LogInformation("Application preparation is ready after {ElapsedMilliseconds} ms. Dependent work is enabled.", state.Snapshot.ElapsedMilliseconds);
        }
        catch (OperationCanceledException exception) when (stoppingToken.IsCancellationRequested)
        {
            state.Finish("cancelled");
            logger.LogDebug(await DiagnosticAsync(exception, stoppingToken), "Startup preparation stopped during {Phase}.", state.Snapshot.Phase);
        }
        catch (Exception exception)
        {
            // Publish failure before diagnostic reads; the listener and readiness barrier stay safe.
            state.Finish("failed");
            logger.LogError(await DiagnosticAsync(exception, stoppingToken), "Startup preparation failed during {Phase}. Dependent work remains unavailable.", state.Snapshot.Phase);
        }
    }

    private async Task<Exception> DiagnosticAsync(Exception exception, CancellationToken ct)
    {
        try
        {
            return await diagnostics.SanitizeAsync(exception, ct);
        }
        catch (Exception diagnosticFailure)
        {
            // This final application boundary must remain available even if diagnostics fail.
            // Preserve both causes while omitting every message whose credentials are unknown.
            return ExceptionDiagnostics.WithoutMessages(new AggregateException(exception, diagnosticFailure));
        }
    }
}
