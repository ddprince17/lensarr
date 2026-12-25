using System.Reflection;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Operations;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class CleanupReviewHeartbeatTests
{
    [TestMethod]
    public async Task HeldWorkRenewsBeyondItsOriginalLease()
    {
        await using var fixture = new TestFixture(new DispatchTestClock(DateTimeOffset.UtcNow));
        var (store, job, _, _) = await CleanupReviewResultsTests.PrepareAsync(fixture);
        var clock = (DispatchTestClock)fixture.Clock;
        using var services = new ServiceCollection().BuildServiceProvider();
        var worker = new CleanupReviewWorker(store, services.GetRequiredService<IServiceScopeFactory>(), new StartupState(clock),
            clock, new RecordingLogger<CleanupReviewWorker>(), fixture.Diagnostics);
        using var lease = new CancellationTokenSource();
        var heartbeat = Renew(worker, job, lease);
        try
        {
            for (var index = 0; index < 5; index++)
            {
                clock.Fire(await clock.ScheduledAsync(TimeSpan.FromSeconds(30)));
                await clock.ScheduledAsync(TimeSpan.FromSeconds(30));
                Assert.IsFalse(lease.IsCancellationRequested);
            }
            Assert.IsTrue(clock.GetUtcNow() > job.LeaseUntil);
            Assert.IsNotNull(await store.CaptureAsync(job, clock.GetUtcNow(), default));
        }
        finally
        {
            await lease.CancelAsync();
            await heartbeat;
        }
    }

    [TestMethod]
    public async Task OneBusyRenewalDoesNotCancelAStillOwnedLease()
    {
        await using var fixture = new TestFixture(new DispatchTestClock(DateTimeOffset.UtcNow));
        var (store, job, _, _) = await CleanupReviewResultsTests.PrepareAsync(fixture);
        var clock = (DispatchTestClock)fixture.Clock;
        var reviews = DispatchProxy.Create<ICleanupReviewStore, ReviewRenewalProxy>();
        var proxy = (ReviewRenewalProxy)reviews;
        proxy.Inner = store;
        proxy.BusyRenewals = 1;
        using var services = new ServiceCollection().BuildServiceProvider();
        var worker = new CleanupReviewWorker(reviews, services.GetRequiredService<IServiceScopeFactory>(), new StartupState(clock),
            clock, new RecordingLogger<CleanupReviewWorker>(), fixture.Diagnostics);
        using var lease = new CancellationTokenSource();
        var heartbeat = Renew(worker, job, lease);
        try
        {
            clock.Fire(await clock.ScheduledAsync(TimeSpan.FromSeconds(30)));
            await proxy.Attempted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.WhenAny(heartbeat, Task.Delay(100));
            Assert.IsNotNull(await store.CaptureAsync(job, clock.GetUtcNow(), default));
            Assert.IsFalse(lease.IsCancellationRequested, "A transient busy failure cancelled a lease with 90 seconds remaining.");
        }
        finally
        {
            await lease.CancelAsync();
            await heartbeat;
        }
    }

    [TestMethod]
    public async Task HeldProviderSurvivesBusyHeartbeatAndCompletesExactlyOnceBeyondInitialLease()
    {
        var clock = new DispatchTestClock(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        var (store, job, _, _) = await CleanupReviewResultsTests.PrepareAsync(fixture);
        var reviews = DispatchProxy.Create<ICleanupReviewStore, ReviewRenewalProxy>();
        var proxy = (ReviewRenewalProxy)reviews;
        proxy.Inner = store;
        proxy.BusyRenewals = 1;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        fixture.Plex.Probe = async (connection, ct) =>
        {
            Interlocked.Increment(ref reads);
            entered.TrySetResult();
            await release.Task.WaitAsync(ct);
            return new ProbeResult(connection.ServerIdentity!, "1", [], []);
        };
        using var services = new ServiceCollection().AddSingleton(new CleanupReviewPreparationService(store, fixture.Sync, fixture.Cleanup, clock)).BuildServiceProvider();
        using var worker = new CleanupReviewWorker(reviews, services.GetRequiredService<IServiceScopeFactory>(), new StartupState(clock),
            clock, new RecordingLogger<CleanupReviewWorker>(), fixture.Diagnostics);
        using var host = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var processing = Process(worker, job, host.Token);
        try
        {
            await entered.Task.WaitAsync(host.Token);
            clock.Fire(await clock.ScheduledAsync(TimeSpan.FromSeconds(30)));
            clock.Fire(await clock.ScheduledAsync(TimeSpan.FromSeconds(2)));
            for (var index = 0; index < 5; index++)
            {
                clock.Fire(await clock.ScheduledAsync(TimeSpan.FromSeconds(30)));
            }
            await clock.ScheduledAsync(TimeSpan.FromSeconds(30));
            Assert.IsFalse(processing.IsCompleted);
            Assert.IsTrue(clock.GetUtcNow() > job.LeaseUntil);
            var duplicate = await store.RequestAsync(job.BatchId, job.Revision, job.Generation, true, clock.GetUtcNow(), default);
            Assert.AreEqual(job.Generation, duplicate.RequestedGeneration);
            Assert.AreEqual("running", duplicate.Status);
            release.TrySetResult();
            await processing.WaitAsync(host.Token);
            Assert.IsTrue((await store.StatusAsync(job.BatchId, clock.GetUtcNow(), default)).CanConfirm);
            Assert.AreEqual(1, reads);
            Assert.AreEqual(7, proxy.Renewals);
            Assert.IsNull(await store.TryClaimAsync("another", clock.GetUtcNow(), clock.GetUtcNow().AddMinutes(2), default));
        }
        finally
        {
            await host.CancelAsync();
            release.TrySetResult();
            await processing;
        }
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    public async Task OwnershipLossHostStopAndPlanCancellationFenceHeldProvider(int cancellationKind)
    {
        var clock = new DispatchTestClock(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        var (store, job, _, _) = await CleanupReviewResultsTests.PrepareAsync(fixture);
        var reviews = DispatchProxy.Create<ICleanupReviewStore, ReviewRenewalProxy>();
        var proxy = (ReviewRenewalProxy)reviews;
        proxy.Inner = store;
        proxy.LoseOwnership = cancellationKind == 0;
        for (var index = 1; index < 6; index++)
        {
            await fixture.Store.WriteAsync(fixture.Connection("plex-" + index));
        }
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Plex.Probe = async (connection, ct) =>
        {
            entered.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }
            finally
            {
                cancelled.TrySetResult();
            }
            return new ProbeResult(connection.ServerIdentity!, "1", [], []);
        };
        using var services = new ServiceCollection().AddSingleton(new CleanupReviewPreparationService(store, fixture.Sync, fixture.Cleanup, clock)).BuildServiceProvider();
        using var worker = new CleanupReviewWorker(reviews, services.GetRequiredService<IServiceScopeFactory>(), new StartupState(clock),
            clock, new RecordingLogger<CleanupReviewWorker>(), fixture.Diagnostics);
        using var host = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var processing = Process(worker, job, host.Token);
        try
        {
            await entered.Task.WaitAsync(host.Token);
            if (cancellationKind == 1)
            {
                await host.CancelAsync();
            }
            else
            {
                if (cancellationKind == 2)
                {
                    var batch = (await fixture.Store.ReadAsync<CleanupBatch>(job.BatchId))!;
                    await fixture.Store.WriteAsync(batch with { CancellationRequestedAt = clock.GetUtcNow() });
                }
                clock.Fire(await clock.ScheduledAsync(TimeSpan.FromSeconds(30)));
            }
            await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await processing.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsFalse((await store.StatusAsync(job.BatchId, clock.GetUtcNow(), default)).CanConfirm);
            Assert.AreEqual(0, fixture.Plex.Deletes);
            var runs = await fixture.HistoryStore.ReadPageAsync(null, null, 1, 10, fixture.Now.AddDays(-1), default);
            Assert.AreEqual(0, runs.Items.Length, "A cancelled review must not create import runs.");
        }
        finally
        {
            await host.CancelAsync();
            await processing;
        }
    }

    [TestMethod]
    public async Task WriterWaitCannotRenewAnExpiredClaimUsingThePreWaitClock()
    {
        var clock = new DispatchTestClock(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        var (store, job, _, _) = await CleanupReviewResultsTests.PrepareAsync(fixture);
        await using var blocker = new SqliteConnection($"Data Source={fixture.DatabasePath}");
        await blocker.OpenAsync();
        await using var writer = blocker.BeginTransaction();
        var waiting = Task.Run(() => store.RenewAsync(job, clock.GetUtcNow(), clock.GetUtcNow().AddMinutes(2), default));
        await Task.Delay(100);
        Assert.IsFalse(waiting.IsCompleted);
        using var timer = clock.CreateTimer(_ =>
        {
        }, null, TimeSpan.FromMinutes(3), Timeout.InfiniteTimeSpan);
        clock.Fire(await clock.ScheduledAsync(TimeSpan.FromMinutes(3)));
        await writer.RollbackAsync();
        Assert.IsFalse(await waiting.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.IsNull(await store.CaptureAsync(job, clock.GetUtcNow(), default));
    }

    [TestMethod]
    public async Task PersistentContentionExpiresWithoutExtendingOrPublishingTheClaim()
    {
        var clock = new DispatchTestClock(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        var (store, job, _, _) = await CleanupReviewResultsTests.PrepareAsync(fixture);
        var reviews = DispatchProxy.Create<ICleanupReviewStore, ReviewRenewalProxy>();
        var proxy = (ReviewRenewalProxy)reviews;
        proxy.Inner = store;
        proxy.BusyRenewals = 100;
        using var services = new ServiceCollection().BuildServiceProvider();
        using var worker = new CleanupReviewWorker(reviews, services.GetRequiredService<IServiceScopeFactory>(), new StartupState(clock),
            clock, new RecordingLogger<CleanupReviewWorker>(), fixture.Diagnostics);
        using var lease = new CancellationTokenSource();
        var heartbeat = Renew(worker, job, lease);
        try
        {
            var expiry = await clock.ScheduledAsync(TimeSpan.FromMinutes(2));
            clock.Fire(await clock.ScheduledAsync(TimeSpan.FromSeconds(30)));
            await clock.ScheduledAsync(TimeSpan.FromSeconds(2));
            Assert.IsFalse(lease.IsCancellationRequested);
            clock.Fire(expiry);
            await heartbeat.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsTrue(lease.IsCancellationRequested);
            Assert.IsNull(await store.CaptureAsync(job, clock.GetUtcNow(), default));
            var recovered = await store.TryClaimAsync("recovered", clock.GetUtcNow(), clock.GetUtcNow().AddMinutes(2), default);
            Assert.IsNotNull(recovered);
            Assert.AreEqual(job.Attempts + 1, recovered.Attempts);
            Assert.IsFalse(await store.RenewAsync(job, clock.GetUtcNow(), clock.GetUtcNow().AddMinutes(2), default));
        }
        finally
        {
            await lease.CancelAsync();
            await heartbeat;
        }
    }

    [TestMethod]
    public async Task RealWriterContentionProducesBusyWhileClaimRemainsLive()
    {
        await using var fixture = new TestFixture();
        var (store, job, _, _) = await CleanupReviewResultsTests.PrepareAsync(fixture);
        await using var blocker = new SqliteConnection($"Data Source={fixture.DatabasePath}");
        await blocker.OpenAsync();
        await using var writer = blocker.BeginTransaction();
        var started = System.Diagnostics.Stopwatch.StartNew();
        var failure = await Assert.ThrowsExactlyAsync<SqliteException>(() => Task.Run(() =>
            store.RenewAsync(job, fixture.Clock.GetUtcNow(), fixture.Clock.GetUtcNow().AddMinutes(2), default)));
        Assert.AreEqual(5, failure.SqliteErrorCode);
        await writer.RollbackAsync();
        Assert.IsNotNull(await store.CaptureAsync(job, fixture.Clock.GetUtcNow(), default));
        Console.WriteLine($"Real SQLite busy after {started.Elapsed.TotalMilliseconds:F0}ms; confirmed lease remaining {(job.LeaseUntil - fixture.Clock.GetUtcNow()).TotalSeconds:F1}s.");
    }

    [TestMethod]
    public async Task UnexpectedRenewalFailureStillCancelsImmediately()
    {
        var clock = new DispatchTestClock(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        var (store, job, _, _) = await CleanupReviewResultsTests.PrepareAsync(fixture);
        var reviews = DispatchProxy.Create<ICleanupReviewStore, ReviewRenewalProxy>();
        var proxy = (ReviewRenewalProxy)reviews;
        proxy.Inner = store;
        proxy.UnexpectedFailure = true;
        using var services = new ServiceCollection().BuildServiceProvider();
        using var worker = new CleanupReviewWorker(reviews, services.GetRequiredService<IServiceScopeFactory>(), new StartupState(clock),
            clock, new RecordingLogger<CleanupReviewWorker>(), fixture.Diagnostics);
        using var lease = new CancellationTokenSource();
        var heartbeat = Renew(worker, job, lease);
        clock.Fire(await clock.ScheduledAsync(TimeSpan.FromSeconds(30)));
        await heartbeat.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsTrue(lease.IsCancellationRequested);
        Assert.AreEqual(1, proxy.Renewals);
    }

    [TestMethod]
    public async Task PendingRenewalCannotOutliveTheConfirmedLeaseOrResumeAfterLateSuccess()
    {
        var clock = new DispatchTestClock(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        var (store, job, _, _) = await CleanupReviewResultsTests.PrepareAsync(fixture);
        var reviews = DispatchProxy.Create<ICleanupReviewStore, ReviewRenewalProxy>();
        var proxy = (ReviewRenewalProxy)reviews;
        proxy.Inner = store;
        proxy.PendingRenewal = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var services = new ServiceCollection().BuildServiceProvider();
        using var worker = new CleanupReviewWorker(reviews, services.GetRequiredService<IServiceScopeFactory>(), new StartupState(clock),
            clock, new RecordingLogger<CleanupReviewWorker>(), fixture.Diagnostics);
        using var lease = new CancellationTokenSource();
        var heartbeat = Renew(worker, job, lease);
        try
        {
            var expiry = await clock.ScheduledAsync(TimeSpan.FromMinutes(2));
            clock.Fire(await clock.ScheduledAsync(TimeSpan.FromSeconds(30)));
            await proxy.Attempted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            clock.Fire(expiry);
            Assert.IsTrue(lease.IsCancellationRequested);
            proxy.PendingRenewal.TrySetResult(true);
            await heartbeat.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsTrue(lease.IsCancellationRequested);
            Assert.IsNull(await store.CaptureAsync(job, clock.GetUtcNow(), default));
            Assert.AreEqual(1, proxy.Renewals);
        }
        finally
        {
            proxy.PendingRenewal.TrySetResult(false);
            await lease.CancelAsync();
            await heartbeat;
        }
    }

    private static Task Process(CleanupReviewWorker worker, CleanupReviewJob job, CancellationToken ct) =>
        (Task)typeof(CleanupReviewWorker).GetMethod("ProcessAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(worker, [job, ct])!;

    private static Task Renew(CleanupReviewWorker worker, CleanupReviewJob job, CancellationTokenSource lease) =>
        (Task)typeof(CleanupReviewWorker).GetMethod("RenewAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(worker, [job, lease])!;

    [TestMethod]
    public async Task WorkerNotificationsCoalesceAndPreserveScheduledRecovery()
    {
        var clock = new DispatchTestClock(DateTimeOffset.UtcNow);
        var wakeup = new WorkerWakeup();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var idle = wakeup.WaitAsync(clock, timeout.Token);
        Assert.IsFalse(idle.IsCompleted);
        wakeup.Notify();
        await idle;

        wakeup.Notify();
        wakeup.Notify();
        await wakeup.WaitAsync(clock, timeout.Token);
        var periodic = wakeup.WaitAsync(clock, timeout.Token);
        Assert.IsFalse(periodic.IsCompleted);
        clock.Fire(await clock.ScheduledAsync(TimeSpan.FromSeconds(2)));
        await periodic;

        using var shutdown = new CancellationTokenSource();
        var stopping = wakeup.WaitAsync(clock, shutdown.Token);
        shutdown.Cancel();
        await Assert.ThrowsExceptionAsync<TaskCanceledException>(() => stopping);
    }
}
