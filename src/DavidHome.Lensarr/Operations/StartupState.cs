using DavidHome.Lensarr.Contracts;

namespace DavidHome.Lensarr.Operations;

/// <summary>Owns a one-shot preparation barrier and public, database-free progress.</summary>
/// <param name="clock">Supplies monotonic elapsed time.</param>
public sealed class StartupState(TimeProvider clock) : IReportingInitializationProgress
{
    private readonly object sync = new();
    private readonly TaskCompletionSource<bool> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly long started = clock.GetTimestamp();
    private long phaseStarted = clock.GetTimestamp();
    private long? finished;
    private string status = "pending";
    private string phase = "starting";
    private string? detail;
    private bool identityReady;
    private int completed;
    private int total;

    /// <summary>Reads a consistent public snapshot without opening either database.</summary>
    public StartupSnapshot Snapshot
    {
        get
        {
            lock (sync)
            {
                var now = finished ?? clock.GetTimestamp();
                return new()
                {
                    Status = status,
                    Phase = detail ?? phase,
                    Message = status switch
                    {
                        "failed" => "Preparation could not finish. Check the server logs.",
                        "cancelled" => "Preparation stopped before it finished.",
                        _ => Message(detail ?? phase)
                    },
                    IdentityReady = identityReady,
                    Ready = status == "ready",
                    CompletedSteps = completed,
                    TotalSteps = total,
                    ElapsedMilliseconds = (long)clock.GetElapsedTime(started, now).TotalMilliseconds,
                    PhaseElapsedMilliseconds = (long)clock.GetElapsedTime(phaseStarted, now).TotalMilliseconds,
                    ErrorCode = status is "failed" or "cancelled" ? "initialization_" + status : null
                };
            }
        }
    }

    /// <summary>Waits for successful preparation, failure or cancellation without throwing a failed job into its consumers.</summary>
    /// <param name="ct">The waiting worker's shutdown token.</param>
    /// <returns>True only after every preparation and recovery step completed.</returns>
    public Task<bool> WaitAsync(CancellationToken ct) => completion.Task.WaitAsync(ct);

    /// <inheritdoc />
    public void Report(string stage)
    {
        if (stage is not ("database-schema" or "reporting-indexes" or "person-lookups" or "tv-index"))
        {
            throw new ArgumentOutOfRangeException(nameof(stage));
        }
        lock (sync)
        {
            if (status == "running" && phase == "reporting")
            {
                detail = stage;
                phaseStarted = clock.GetTimestamp();
            }
        }
    }

    internal void Begin(string next, int steps)
    {
        lock (sync)
        {
            status = "running";
            phase = next;
            detail = null;
            total = steps;
            phaseStarted = clock.GetTimestamp();
        }
    }

    internal void CompleteStep()
    {
        lock (sync)
        {
            completed++;
            identityReady |= phase == "identity";
        }
    }

    internal void Finish(string result)
    {
        lock (sync)
        {
            if (completion.Task.IsCompleted)
            {
                return;
            }
            status = result;
            finished = clock.GetTimestamp();
            if (result == "ready")
            {
                phase = "ready";
                detail = null;
            }
            completion.TrySetResult(result == "ready");
        }
    }

    private static string Message(string value) => value switch
    {
        "identity" => "Preparing sign-in",
        "reporting" or "database-schema" or "reporting-indexes" or "person-lookups" or "tv-index" => "Preparing library data",
        "demo" => "Preparing demo data",
        "sync-recovery" or "cleanup-recovery" or "report-recovery" or "notification-recovery" => "Checking unfinished work",
        "ready" => "Lensarr is ready",
        _ => "Starting Lensarr"
    };
}
