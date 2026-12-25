using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Operations;

/// <summary>One bounded durable preparation worker; never queues or executes deletion.</summary>
/// <param name="reviews">Indexed scheduling, claims and safe outcomes.</param>
/// <param name="scopes">Fresh preparation dependencies for each claimed generation.</param>
/// <param name="startup">The canonical preparation and recovery barrier.</param>
/// <param name="clock">Authoritative due times and leases.</param>
/// <param name="logger">Credential-safe operation diagnostics.</param>
/// <param name="diagnostics">Sanitized complete exception evidence.</param>
public sealed class CleanupReviewWorker(ICleanupReviewStore reviews, IServiceScopeFactory scopes, StartupState startup,
    TimeProvider clock, ILogger<CleanupReviewWorker> logger, IExceptionDiagnostics diagnostics) : BackgroundService
{
    private readonly WorkerWakeup wakeup = new();

    internal void Notify() => wakeup.Notify();

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            if (!await startup.WaitAsync(stoppingToken).ConfigureAwait(false))
            {
                return;
            }
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await reviews.CatchUpAsync(25, clock.GetUtcNow(), stoppingToken).ConfigureAwait(false);
                    var now = clock.GetUtcNow();
                    var job = await reviews.TryClaimAsync(Guid.NewGuid().ToString("N"), now, now.AddMinutes(2), stoppingToken).ConfigureAwait(false);
                    if (job is not null)
                    {
                        await ProcessAsync(job, stoppingToken).ConfigureAwait(false);
                        continue;
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    logger.LogError(await diagnostics.SanitizeAsync(exception).ConfigureAwait(false), "Cleanup review scheduling failed.");
                }
                await wakeup.WaitAsync(clock, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException exception) when (stoppingToken.IsCancellationRequested)
        {
            logger.LogDebug(await diagnostics.SanitizeAsync(exception).ConfigureAwait(false), "Cleanup review worker stopped.");
        }
    }

    private async Task ProcessAsync(CleanupReviewJob job, CancellationToken stoppingToken)
    {
        using var lease = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var heartbeat = RenewAsync(job, lease);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var completed = await scope.ServiceProvider.GetRequiredService<CleanupReviewPreparationService>().ProcessAsync(job, lease.Token).ConfigureAwait(false);
            if (!completed)
            {
                await reviews.FailAsync(job, clock.GetUtcNow(), stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException exception) when (lease.IsCancellationRequested)
        {
            logger.LogDebug(await diagnostics.SanitizeAsync(exception).ConfigureAwait(false),
                "Cleanup review generation {Generation} for {BatchId} stopped after {Reason} cancellation.",
                job.Generation, job.BatchId, stoppingToken.IsCancellationRequested ? "host shutdown" : "lease ownership or expiry");
        }
        catch (Exception exception)
        {
            logger.LogError(await diagnostics.SanitizeAsync(exception).ConfigureAwait(false),
                "Cleanup review generation {Generation} for {BatchId} failed.", job.Generation, job.BatchId);
            await reviews.FailAsync(job, clock.GetUtcNow(), stoppingToken).ConfigureAwait(false);
        }
        finally
        {
            await lease.CancelAsync().ConfigureAwait(false);
            await heartbeat.ConfigureAwait(false);
        }
    }

    private async Task RenewAsync(CleanupReviewJob job, CancellationTokenSource lease)
    {
        var confirmedUntil = job.LeaseUntil;
        // Arm the deadline before any database work. A blocked renewal never extends ownership.
        await using var deadline = clock.CreateTimer(_ => lease.Cancel(), null,
            confirmedUntil > clock.GetUtcNow() ? confirmedUntil - clock.GetUtcNow() : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
        var delay = TimeSpan.FromSeconds(30);
        try
        {
            while (!lease.IsCancellationRequested)
            {
                await Task.Delay(delay, clock, lease.Token).ConfigureAwait(false);
                var now = clock.GetUtcNow();
                if (now >= confirmedUntil)
                {
                    await lease.CancelAsync().ConfigureAwait(false);
                    return;
                }
                var until = now.AddMinutes(2);
                try
                {
                    if (!await reviews.RenewAsync(job, now, until, lease.Token).ConfigureAwait(false))
                    {
                        logger.LogWarning("Cleanup review generation {Generation} for {BatchId} lost lease ownership.", job.Generation, job.BatchId);
                        await lease.CancelAsync().ConfigureAwait(false);
                        return;
                    }
                    if (lease.IsCancellationRequested || clock.GetUtcNow() >= confirmedUntil)
                    {
                        await lease.CancelAsync().ConfigureAwait(false);
                        return;
                    }
                    confirmedUntil = until;
                    deadline.Change(confirmedUntil - clock.GetUtcNow(), Timeout.InfiniteTimeSpan);
                    delay = TimeSpan.FromSeconds(30);
                }
                catch (SqliteException exception) when (exception.SqliteErrorCode is 5 or 6)
                {
                    logger.LogWarning(await diagnostics.SanitizeAsync(exception).ConfigureAwait(false),
                        "Cleanup review generation {Generation} for {BatchId} lease renewal is contended; retrying only within the confirmed lease ending {LeaseUntil}.",
                        job.Generation, job.BatchId, confirmedUntil);
                    delay = TimeSpan.FromSeconds(2);
                }
            }
        }
        catch (OperationCanceledException exception) when (lease.IsCancellationRequested)
        {
            logger.LogDebug(await diagnostics.SanitizeAsync(exception).ConfigureAwait(false),
                "Cleanup review generation {Generation} for {BatchId} ended lease renewal.", job.Generation, job.BatchId);
        }
        catch (Exception exception)
        {
            logger.LogError(await diagnostics.SanitizeAsync(exception).ConfigureAwait(false),
                "Cleanup review generation {Generation} for {BatchId} could not renew its lease.", job.Generation, job.BatchId);
            await lease.CancelAsync().ConfigureAwait(false);
        }
    }
}
