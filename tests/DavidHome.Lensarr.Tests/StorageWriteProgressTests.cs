using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class StorageWriteProgressTests
{
    [TestMethod]
    public async Task NotificationsAreBoundedAndOnlyTheReturnedTaskConfirmsDurability()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var updates = new RecordingWriteProgress();
        var changes = Enumerable.Range(0, 1025).Select(index => ModelJson.Change(new SyncRun { Id = "run-" + index })).ToArray();
        await fixture.Store.CommitWithProgressAsync(changes, updates);
        CollectionAssert.AreEqual(new[] { StorageWriteStage.Waiting, StorageWriteStage.Canonical, StorageWriteStage.Projection, StorageWriteStage.Commit },
            updates.Updates.Select(update => update.Stage).Distinct().ToArray());
        Assert.AreEqual(9, updates.Updates.Count);
        Assert.AreEqual(1025, updates.Updates.Last().RecordsProcessed);
        Assert.AreEqual(1025, (await fixture.Store.ReadAllAsync<SyncRun>()).Length);
    }

    [DataTestMethod]
    [DataRow(StorageWriteStage.Canonical, false)]
    [DataRow(StorageWriteStage.Projection, false)]
    [DataRow(StorageWriteStage.Commit, false)]
    [DataRow(StorageWriteStage.Commit, true)]
    public async Task ObserverFailureOrCancellationRollsBackAndReleasesWriter(StorageWriteStage stage, bool cancel)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        using var cancellation = new CancellationTokenSource();
        var observer = new RecordingWriteProgress(value =>
        {
            if (value.Stage == stage)
            {
                if (cancel)
                {
                    cancellation.Cancel();
                }
                else
                {
                    throw new IOException("Synthetic observer failure");
                }
            }
        });
        var changes = new[] { ModelJson.Change(new SyncRun { Id = "not-committed" }) };
        if (cancel)
        {
            await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => fixture.Store.CommitWithProgressAsync(changes, observer, cancellation.Token));
        }
        else
        {
            await Assert.ThrowsExceptionAsync<IOException>(() => fixture.Store.CommitWithProgressAsync(changes, observer));
        }
        Assert.IsNull(await fixture.Store.ReadAsync<SyncRun>("not-committed"));
        await fixture.Store.WriteAsync(new SyncRun { Id = "next-writer" });
        Assert.IsNotNull(await fixture.Store.ReadAsync<SyncRun>("next-writer"));
    }
}
