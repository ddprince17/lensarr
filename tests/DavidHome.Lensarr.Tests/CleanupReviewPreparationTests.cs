using DavidHome.Lensarr.Storage.Sqlite;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class CleanupReviewPreparationTests
{
    [TestMethod]
    public async Task ProvisionalPreparationDoesNotReadProvidersAndNeverAuthorizesExecution()
    {
        await using var fixture = new TestFixture();
        var (store, job, _, _) = await CleanupReviewResultsTests.PrepareAsync(fixture, ready: false);
        fixture.Plex.Read = _ => throw new InvalidOperationException("Provisional preparation must not read providers.");
        var preparation = new CleanupReviewPreparationService(store, fixture.Sync, fixture.Cleanup, fixture.Clock);
        Assert.IsTrue(await preparation.ProcessAsync(job, default));
        var status = await store.StatusAsync(job.BatchId, fixture.Clock.GetUtcNow(), default);
        Assert.AreEqual("provisional", status.Status);
        Assert.IsFalse(status.CanConfirm);
        Assert.AreEqual(1, status.TotalCount);
        Assert.IsNull(await store.TryClaimAsync("next", fixture.Clock.GetUtcNow(), fixture.Clock.GetUtcNow().AddMinutes(2), default));
        Assert.AreEqual(0, fixture.Plex.Deletes);
    }

    [TestMethod]
    public async Task ProviderHeldRefreshAllowsMetadataAndAccountReadsAndDeduplicatesRequests()
    {
        await using var fixture = new TestFixture();
        var (store, job, _, _) = await CleanupReviewResultsTests.PrepareAsync(fixture);
        var sources = await fixture.Store.ReadAllAsync<SourceItem>();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        fixture.Plex.Read = async ct =>
        {
            Interlocked.Increment(ref reads);
            entered.TrySetResult();
            await release.Task.WaitAsync(ct);
            return new ConnectorSnapshot { CatalogComplete = true, Items = [.. sources] };
        };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var preparation = new CleanupReviewPreparationService(store, fixture.Sync, fixture.Cleanup, fixture.Clock);
        var processing = preparation.ProcessAsync(job, timeout.Token);
        try
        {
            await entered.Task.WaitAsync(timeout.Token);
            var status = await store.StatusAsync(job.BatchId, fixture.Clock.GetUtcNow(), timeout.Token).WaitAsync(TimeSpan.FromSeconds(1));
            Assert.AreEqual("running", status.Status);
            Assert.IsFalse(status.CanConfirm);
            var duplicates = await Task.WhenAll(Enumerable.Range(0, 12).Select(index => Task.Run(() =>
                new SqliteCleanupReviewStore(fixture.DatabasePath).RequestAsync(job.BatchId, job.Revision,
                    job.Generation, index % 2 == 0, fixture.Clock.GetUtcNow(), timeout.Token))));
            Assert.IsTrue(duplicates.All(duplicate => duplicate.RequestedGeneration == job.Generation && duplicate.Status == "running"));
            using var account = await fixture.Gate.EnterAccountChangeAsync(timeout.Token).WaitAsync(TimeSpan.FromSeconds(1));
            Assert.IsFalse(processing.IsCompleted);
        }
        finally
        {
            release.TrySetResult();
        }
        Assert.IsTrue(await processing);
        Assert.AreEqual(1, reads);
        Assert.AreEqual(0, fixture.Plex.Deletes);
        Assert.IsTrue((await store.StatusAsync(job.BatchId, fixture.Clock.GetUtcNow(), default)).CanConfirm);
    }
}
