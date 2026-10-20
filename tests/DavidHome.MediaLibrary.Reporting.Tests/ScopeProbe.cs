namespace DavidHome.MediaLibrary.Reporting.Tests;

internal sealed class ScopeProbe : IDisposable
{
    private readonly TaskCompletionSource disposed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Disposed => disposed.Task;
    public void Dispose() => disposed.TrySetResult();
}
