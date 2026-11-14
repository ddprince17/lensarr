using DavidHome.Lensarr.Core;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class ImportOperationLeaseTests
{
    [TestMethod]
    public async Task ExternalReadAllowsAccountChangesButRetainsGlobalCleanupAndImportExclusion()
    {
        using var gate = new OperationGate();
        var import = await gate.EnterImportAsync(default);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var read = import.ReadExternalAsync(() =>
        {
            entered.SetResult();
            return finish.Task;
        }, default);
        await entered.Task;
        using (await gate.EnterAccountChangeAsync().WaitAsync(TimeSpan.FromSeconds(2)))
        {
            using var cancellation = new CancellationTokenSource();
            var cleanup = gate.EnterAsync(cancellation.Token);
            var secondImport = gate.EnterImportAsync(cancellation.Token);
            Assert.IsFalse(cleanup.IsCompleted);
            Assert.IsFalse(secondImport.IsCompleted);
            cancellation.Cancel();
            await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => cleanup);
            await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => secondImport);
        }
        finish.SetResult(42);
        Assert.AreEqual(42, await read);
        using var blocked = new CancellationTokenSource();
        var account = gate.EnterAccountChangeAsync(blocked.Token);
        Assert.IsFalse(account.IsCompleted, "Account ownership must be restored before external read returns.");
        blocked.Cancel();
        await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => account);
        import.Dispose();
        import.Dispose();
        using var next = await gate.EnterAsync().WaitAsync(TimeSpan.FromSeconds(2));
    }

    [TestMethod]
    public async Task CancellationDuringAccountReacquisitionNeverReleasesAnotherOwnersLease()
    {
        using var gate = new OperationGate();
        var import = await gate.EnterImportAsync(default);
        using var cancellation = new CancellationTokenSource();
        var finish = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var read = import.ReadExternalAsync(() => finish.Task, cancellation.Token);
        var account = await gate.EnterAccountChangeAsync();
        finish.SetResult(1);
        cancellation.Cancel();
        Assert.IsTrue(await read.ContinueWith(task => task.IsCanceled, TaskScheduler.Default).WaitAsync(TimeSpan.FromSeconds(2)));
        import.Dispose();
        import.Dispose();
        using var waiting = new CancellationTokenSource();
        var next = gate.EnterAsync(waiting.Token);
        Assert.IsFalse(next.IsCompleted, "Disposing cancelled import must not release the account owner's lease.");
        account.Dispose();
        using var exclusive = await next.WaitAsync(TimeSpan.FromSeconds(2));
    }

    [TestMethod]
    public async Task CancellationDuringInitialAccountAcquisitionReleasesGlobalOwnership()
    {
        using var gate = new OperationGate();
        var account = await gate.EnterAccountChangeAsync();
        using var cancellation = new CancellationTokenSource();
        var import = gate.EnterImportAsync(cancellation.Token);
        Assert.IsFalse(import.IsCompleted);
        cancellation.Cancel();
        await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => import);
        account.Dispose();
        using var next = await gate.EnterAsync().WaitAsync(TimeSpan.FromSeconds(2));
    }

    [TestMethod]
    public async Task QueuedImportReacquisitionPrecedesLaterAccountRequests()
    {
        using var gate = new OperationGate();
        var import = await gate.EnterImportAsync(default);
        // Inline completion makes reacquisition reach its semaphore wait before later requests are queued.
        var finish = new TaskCompletionSource<int>();
        var read = import.ReadExternalAsync(() => finish.Task, default);
        var account = await gate.EnterAccountChangeAsync();
        finish.SetResult(1);
        var later = Enumerable.Range(0, 10).Select(_ => gate.EnterAccountChangeAsync()).ToArray();
        account.Dispose();
        Assert.AreEqual(1, await read.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.IsTrue(later.All(task => !task.IsCompleted));
        import.Dispose();
        foreach (var task in later)
        {
            using var next = await task.WaitAsync(TimeSpan.FromSeconds(2));
        }
    }

    [TestMethod]
    public async Task SynchronousReadFailureRestoresOwnershipAndDoubleDisposeReleasesExactlyOnce()
    {
        using var gate = new OperationGate();
        var import = await gate.EnterImportAsync(default);
        await Assert.ThrowsExceptionAsync<IOException>(() => import.ReadExternalAsync<int>(() => throw new IOException("synthetic"), default));
        using var cancellation = new CancellationTokenSource();
        var account = gate.EnterAccountChangeAsync(cancellation.Token);
        Assert.IsFalse(account.IsCompleted);
        cancellation.Cancel();
        await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => account);
        import.Dispose();
        import.Dispose();
        using var next = await gate.EnterAsync().WaitAsync(TimeSpan.FromSeconds(2));
    }
}
