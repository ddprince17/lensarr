using System.Collections.Concurrent;
using DavidHome.Lensarr.Operations;

namespace DavidHome.Lensarr.Tests;

internal sealed class StartupPreparationControl : IDisposable
{
    private readonly ConcurrentDictionary<string, TaskCompletionSource> entered = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource> released = new();
    private readonly ManualResetEventSlim reporting = new();
    public bool SynchronousReporting { get; set; }
    public string? FailurePhase { get; set; }
    public List<string> Completed { get; } = [];

    public Task EnteredAsync(string phase) => Signal(entered, phase).Task.WaitAsync(TimeSpan.FromSeconds(15));

    public void Release(string phase)
    {
        Signal(released, phase).TrySetResult();
        if (phase == "reporting")
        {
            reporting.Set();
        }
    }

    public void ReleaseAll()
    {
        foreach (var phase in new[] { "identity", "reporting", "demo", "sync-recovery", "cleanup-recovery", "report-recovery", "notification-recovery" })
        {
            Release(phase);
        }
    }

    public async Task RunAsync(StartupStep step, CancellationToken ct)
    {
        Signal(entered, step.Phase).TrySetResult();
        if (SynchronousReporting && step.Phase == "reporting")
        {
            reporting.Wait(ct);
        }
        else
        {
            await Signal(released, step.Phase).Task.WaitAsync(ct);
        }
        if (FailurePhase == step.Phase)
        {
            throw new InvalidOperationException("synthetic-private-startup-sentinel");
        }
        await step.Run(ct);
        lock (Completed)
        {
            Completed.Add(step.Phase);
        }
    }

    private static TaskCompletionSource Signal(ConcurrentDictionary<string, TaskCompletionSource> signals, string phase) =>
        signals.GetOrAdd(phase, _ => new(TaskCreationOptions.RunContinuationsAsynchronously));

    public void Dispose() => reporting.Dispose();
}
