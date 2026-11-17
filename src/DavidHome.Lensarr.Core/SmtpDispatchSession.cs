using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;
using Microsoft.Extensions.Logging;

namespace DavidHome.Lensarr.Core;

/// <summary>Supervises one bounded SMTP call and its durable lease renewal without holding application gates.</summary>
/// <param name="lease">The global SMTP-only coordination record.</param>
/// <param name="clock">The controllable dispatcher clock.</param>
/// <param name="logger">Sanitized renewal and expected shutdown diagnostics.</param>
/// <param name="diagnostics">Credential-safe complete exception evidence.</param>
public sealed class SmtpDispatchSession(SmtpDispatchLease lease, TimeProvider clock, ILogger<SmtpDispatchSession> logger, IExceptionDiagnostics diagnostics)
{
    /// <summary>Runs one submission with an awaited renewal task and a sixty-second overall transport deadline.</summary>
    /// <param name="owner">The durable SMTP claim held by this dispatcher.</param>
    /// <param name="submit">The scoped sender operation; success means known SMTP acceptance.</param>
    /// <param name="ct">Host shutdown or explicit caller cancellation.</param>
    /// <returns>A task completing after the sender and renewal task have both stopped.</returns>
    public async Task SubmitAsync(string owner, Func<CancellationToken, Task> submit, CancellationToken ct)
    {
        if (!await lease.RenewAsync(owner, ct).ConfigureAwait(false))
        {
            throw new SmtpSubmissionException("The SMTP dispatcher lost its claim before submission. No email was sent by this attempt.", true);
        }
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60), clock);
        using var transport = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
        using var stopRenewal = new CancellationTokenSource();
        var renewal = RenewAsync(owner, transport, stopRenewal.Token);
        try
        {
            await submit(transport.Token).ConfigureAwait(false);
        }
        finally
        {
            await stopRenewal.CancelAsync().ConfigureAwait(false);
            try
            {
                await renewal.ConfigureAwait(false);
            }
            catch (OperationCanceledException exception) when (stopRenewal.IsCancellationRequested)
            {
                logger.LogDebug(await diagnostics.SanitizeAsync(exception).ConfigureAwait(false), "SMTP lease renewal stopped after submission ended.");
            }
            catch (Exception exception)
            {
                // The transport has already stopped. A known SMTP acceptance must remain accepted even if renewal failed.
                logger.LogError(await diagnostics.SanitizeAsync(exception).ConfigureAwait(false), "SMTP lease renewal failed; transport cancellation was requested.");
            }
        }
    }

    private async Task RenewAsync(string owner, CancellationTokenSource transport, CancellationToken ct)
    {
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(20), clock, ct).ConfigureAwait(false);
                if (!await lease.RenewAsync(owner, ct).ConfigureAwait(false))
                {
                    throw new ReportingException("The active SMTP lease is no longer owned by this dispatcher.", 409);
                }
            }
        }
        catch
        {
            // The supervised caller observes and logs the original cause after the transport has stopped.
            await transport.CancelAsync().ConfigureAwait(false);
            throw;
        }
    }
}
