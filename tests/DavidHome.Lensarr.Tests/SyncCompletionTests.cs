using System.Text.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class SyncCompletionTests
{
    [TestMethod]
    public async Task SnapshotAndFinalReconciliationMustCommitBeforeTheirCompletionIsPublished()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        fixture.Plex.Snapshot = new ConnectorSnapshot { Items = [fixture.Movie("plex")], CatalogComplete = true };
        var snapshotEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var snapshotRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reconcileEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reconcileRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finalEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finalRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new InterceptingReportingStore(fixture.Store)
        {
            BeforeCommit = async (changes, ct) =>
            {
                if (changes.Any(change => change.Type == nameof(SourceItem)))
                {
                    snapshotEntered.TrySetResult();
                    await snapshotRelease.Task.WaitAsync(ct);
                }
                if (changes.Any(change => change.Type == nameof(ContentIdentity)))
                {
                    reconcileEntered.TrySetResult();
                    await reconcileRelease.Task.WaitAsync(ct);
                }
                if (changes.Any(change => change.Type == nameof(SyncRun) &&
                    JsonSerializer.Deserialize<SyncRun>(change.Json!, ModelJson.Options)!.ReportingReady == true))
                {
                    finalEntered.TrySetResult();
                    await finalRelease.Task.WaitAsync(ct);
                }
            }
        };
        var import = CreateSync(fixture, store).RefreshAsync();
        try
        {
            await snapshotEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var saving = (await fixture.Store.ReadAllAsync<SyncRun>()).Single();
            Assert.AreEqual(SyncRunStatus.Running, saving.Status);
            Assert.AreEqual(SyncRunStage.Saving, saving.Stage);
            Assert.AreEqual(SyncPhase.Saving, fixture.SyncStatus.Phase);
            Assert.IsNull(saving.FinishedAt);
            Assert.IsFalse(saving.SourceCommitted);
            Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<SourceItem>()).Length);

            snapshotRelease.TrySetResult();
            await reconcileEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var imported = (await fixture.Store.ReadAllAsync<SyncRun>()).Single();
            Assert.AreEqual(SyncRunStatus.Succeeded, imported.Status);
            Assert.IsTrue(imported.SourceCommitted);
            Assert.IsNotNull(imported.FinishedAt);
            Assert.AreEqual(false, imported.ReportingReady);
            Assert.IsNull(imported.BatchFinishedAt);
            Assert.IsTrue(fixture.SyncStatus.Running);
            Assert.IsNull(fixture.SyncStatus.ActiveConnectionId);
            Assert.AreEqual(SyncPhase.ReconcilingCatalog, fixture.SyncStatus.Phase);
            reconcileRelease.TrySetResult();
            await finalEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.AreEqual(SyncPhase.Finalizing, fixture.SyncStatus.Phase);
            Assert.IsTrue(fixture.SyncStatus.Running);
            Assert.AreEqual(false, (await fixture.Store.ReadAllAsync<SyncRun>()).Single().ReportingReady);
        }
        finally
        {
            snapshotRelease.TrySetResult();
            reconcileRelease.TrySetResult();
            finalRelease.TrySetResult();
            await import;
        }
        var finished = (await fixture.Store.ReadAllAsync<SyncRun>()).Single();
        Assert.AreEqual(true, finished.ReportingReady);
        Assert.IsTrue(finished.BatchFinishedAt >= finished.FinishedAt);
        Assert.IsTrue(finished.ElapsedMilliseconds >= 0);
        Assert.IsTrue(finished.BatchElapsedMilliseconds >= finished.ElapsedMilliseconds);
        Assert.IsFalse(fixture.SyncStatus.Running);
        Assert.IsNull(fixture.SyncStatus.Phase);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task FailedOrCancelledSnapshotNeverClaimsDurableSourceSuccess(bool cancel)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        fixture.Plex.Snapshot = new ConnectorSnapshot { Items = [fixture.Movie("plex")] };
        using var cancellation = new CancellationTokenSource();
        var store = new InterceptingReportingStore(fixture.Store)
        {
            BeforeCommit = (changes, ct) =>
            {
                if (changes.Any(change => change.Type == nameof(SourceItem)))
                {
                    if (cancel)
                    {
                        cancellation.Cancel();
                        ct.ThrowIfCancellationRequested();
                    }
                    throw new IOException("fixture storage failure");
                }
                return Task.CompletedTask;
            }
        };
        var sync = CreateSync(fixture, store);
        if (cancel)
        {
            await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => sync.RefreshAsync(cancellation.Token));
        }
        else
        {
            await Assert.ThrowsExceptionAsync<IOException>(() => sync.RefreshAsync());
        }
        var run = (await fixture.Store.ReadAllAsync<SyncRun>()).Single();
        Assert.AreEqual(cancel ? SyncRunStatus.Cancelled : SyncRunStatus.Interrupted, run.Status);
        Assert.IsFalse(run.SourceCommitted);
        Assert.AreEqual(false, run.ReportingReady);
        Assert.AreEqual(0, run.Counts.Movies);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<SourceItem>()).Length);
        Assert.IsFalse(sync.Running);
    }

    [TestMethod]
    public async Task TerminalDiagnosticFailureRetainsDurableSourceAndRecoveryDoesNotClaimReportingReady()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        fixture.Plex.Snapshot = new ConnectorSnapshot { Items = [fixture.Movie("plex")] };
        var store = new InterceptingReportingStore(fixture.Store)
        {
            BeforeCommit = (changes, ct) =>
            {
                if (changes.Any(change => change.Type == nameof(SyncRun) &&
                    JsonSerializer.Deserialize<SyncRun>(change.Json!, ModelJson.Options)!.Status == SyncRunStatus.Succeeded))
                {
                    throw new IOException("fixture diagnostic failure");
                }
                return Task.CompletedTask;
            }
        };
        await Assert.ThrowsExceptionAsync<IOException>(() => CreateSync(fixture, store).RefreshAsync());
        var run = (await fixture.Store.ReadAllAsync<SyncRun>()).Single();
        Assert.IsTrue(run.SourceCommitted);
        Assert.AreEqual(1, run.Counts.Movies);
        Assert.AreEqual(SyncRunStatus.Interrupted, run.Status);
        Assert.AreEqual(false, run.ReportingReady);
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<SourceItem>()).Length);

        await fixture.Store.WriteAsync(run with { Status = SyncRunStatus.Succeeded });
        await fixture.History.RecoverAsync(default);
        Assert.AreEqual(SyncRunStatus.Interrupted, (await fixture.Store.ReadAllAsync<SyncRun>()).Single().Status);
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<SourceItem>()).Length);
    }

    private static SyncService CreateSync(TestFixture fixture, InterceptingReportingStore store)
    {
        var history = new SyncHistoryService(store, fixture.HistoryStore, new ReportingRuntime(false), fixture.Clock,
            fixture.SyncLogger, fixture.Diagnostics);
        return new SyncService(store, new CatalogService(store), fixture.Gate, [fixture.Plex], new ReportingRuntime(false), fixture.SyncStatus,
            history, fixture.SamplingLogger, fixture.Diagnostics);
    }

    [TestMethod]
    public async Task ReconciliationFailureKeepsImportedSourceButNeverClaimsReportingReadiness()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        fixture.Plex.Snapshot = new ConnectorSnapshot { Items = [fixture.Movie("plex")] };
        var store = new InterceptingReportingStore(fixture.Store)
        {
            BeforeCommit = (changes, ct) => changes.Any(change => change.Type == nameof(ContentIdentity))
                ? Task.FromException(new IOException("fixture reconciliation failure")) : Task.CompletedTask
        };
        await Assert.ThrowsExceptionAsync<IOException>(() => CreateSync(fixture, store).RefreshAsync());
        var run = (await fixture.Store.ReadAllAsync<SyncRun>()).Single();
        Assert.IsTrue(run.SourceCommitted);
        Assert.AreEqual(false, run.ReportingReady);
        Assert.AreEqual(SyncRunStatus.Interrupted, run.Status);
        Assert.AreEqual(1, run.Counts.Movies);
        Assert.IsNotNull(run.BatchFinishedAt);
        Assert.IsTrue(run.BatchElapsedMilliseconds >= run.ElapsedMilliseconds);
        Assert.IsFalse(fixture.SyncStatus.Running);
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<SourceItem>()).Length);
    }

    [TestMethod]
    public async Task ElapsedDurationsStayMonotonicWhenTheUtcClockMovesBackwards()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        fixture.Plex.Read = ct =>
        {
            clock.Now = clock.Now.AddDays(-1);
            return Task.FromResult(new ConnectorSnapshot());
        };
        await fixture.Sync.RefreshAsync();
        var run = (await fixture.Store.ReadAllAsync<SyncRun>()).Single();
        Assert.IsTrue(run.FinishedAt < run.StartedAt);
        Assert.IsTrue(run.ElapsedMilliseconds >= 0);
        Assert.IsTrue(run.BatchElapsedMilliseconds >= run.ElapsedMilliseconds);
        Assert.AreEqual(true, run.ReportingReady);
    }
}
