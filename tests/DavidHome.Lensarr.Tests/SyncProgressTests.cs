using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class SyncProgressTests
{
    [TestMethod]
    public void PollingAndClockCorrectionsNeverInventProgress()
    {
        var clock = new SyncProgressClock();
        var status = new SyncStatus(clock);
        status.Started();
        status.ConnectionStarted("jf");
        status.Report(new ProviderReadProgress("jf", SyncPhase.ReadingCatalog, 100, 0, 1));
        var first = status.Progress!;
        clock.Seconds = 30;
        clock.Utc = clock.Utc.AddDays(-1);
        var polled = status.Progress!;
        Assert.AreEqual(30000d, polled.ElapsedMilliseconds);
        Assert.AreEqual(30000d, polled.LastProgressAgoMilliseconds);
        Assert.AreEqual(first.LastProgressAt, polled.LastProgressAt);
        status.Report(new ProviderReadProgress("other", SyncPhase.ReadingCounters, 0, 900, 1));
        status.Report(new ProviderReadProgress("jf", SyncPhase.ReadingCatalog, 0, 0, 0));
        Assert.AreEqual(polled, status.Progress);
        status.Report(new ProviderReadProgress("jf", null, 0, 200, 1));
        Assert.AreEqual(0d, status.Progress!.LastProgressAgoMilliseconds);
        Assert.AreEqual(200L, status.Progress.CounterRowsRead);
        Assert.AreEqual(2L, status.Progress.PagesRead);
        status.ConnectionStarted("plex");
        Assert.AreEqual(0L, status.Progress!.CounterRowsRead);
        status.Completed();
        Assert.IsNull(status.Progress);
    }

    [TestMethod]
    public void StorageObserverOnlyChangesMemoryAndNeverClaimsCompletion()
    {
        var status = new SyncStatus();
        status.Started();
        status.ConnectionStarted("jf");
        var observer = new SyncWriteProgress(status, "jf");
        observer.Report(new StorageWriteProgress(StorageWriteStage.Canonical, 256, 512));
        Assert.AreEqual(SyncPhase.Saving, status.Progress!.Phase);
        observer.Report(new StorageWriteProgress(StorageWriteStage.Projection, 512, 512));
        Assert.AreEqual(SyncPhase.UpdatingReports, status.Progress!.Phase);
        observer.Report(new StorageWriteProgress(StorageWriteStage.Commit, 512, 512));
        Assert.AreEqual(SyncPhase.Committing, status.Progress!.Phase);
        Assert.IsTrue(status.Running);
        Assert.AreEqual(512, status.Progress.RecordsProcessed);
        status.Completed();
        observer.Report(new StorageWriteProgress(StorageWriteStage.Canonical, 1, 1));
        Assert.IsNull(status.Progress);
    }
}
