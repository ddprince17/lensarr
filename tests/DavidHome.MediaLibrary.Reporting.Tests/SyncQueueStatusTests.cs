using System.Net;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class SyncQueueStatusTests
{
    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CompletedConnectionKeepsItsOutcomeWhileTheRestOfTheBatchIsRunning(bool jellyfinFails)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteManyAsync([
            fixture.Connection("jellyfin", ProviderKind.Jellyfin),
            fixture.Connection("plex"),
            fixture.Connection("tautulli", ProviderKind.Tautulli)
        ]);
        if (jellyfinFails)
        {
            fixture.Jellyfin.ReadFailure = new ProviderHttpException(HttpStatusCode.Unauthorized);
        }
        var plexStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releasePlex = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Plex.Read = async ct =>
        {
            plexStarted.TrySetResult();
            await releasePlex.Task.WaitAsync(ct);
            return fixture.Plex.Snapshot;
        };
        var queueId = fixture.SyncStatus.RegisterQueued(null);
        Assert.IsTrue(fixture.SyncStatus.AllConnectionsQueued);
        var import = fixture.Sync.RefreshAsync(actor: "admin", trigger: "manual", queueId: queueId);
        try
        {
            await plexStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var runs = await fixture.Store.ReadAllAsync<SyncRun>();

            Assert.AreEqual(jellyfinFails ? SyncRunStatus.Failed : SyncRunStatus.Succeeded,
                runs.Single(run => run.ConnectionId == "jellyfin").Status);
            Assert.AreEqual(SyncRunStatus.Running, runs.Single(run => run.ConnectionId == "plex").Status);
            Assert.AreEqual(SyncRunStatus.Queued, runs.Single(run => run.ConnectionId == "tautulli").Status);
            Assert.IsTrue(fixture.SyncStatus.Running);
            Assert.IsTrue(fixture.SyncStatus.Queued);
            Assert.AreEqual("plex", fixture.SyncStatus.ActiveConnectionId);
            Assert.IsFalse(fixture.SyncStatus.AllConnectionsQueued);
            Assert.AreEqual(0, fixture.SyncStatus.QueuedConnectionIds.Length);

            var nextConnection = fixture.SyncStatus.RegisterQueued("jellyfin");
            var nextBatch = fixture.SyncStatus.RegisterQueued(null);
            try
            {
                CollectionAssert.AreEqual(new[] { "jellyfin" }, fixture.SyncStatus.QueuedConnectionIds);
                Assert.IsTrue(fixture.SyncStatus.AllConnectionsQueued);
            }
            finally
            {
                fixture.SyncStatus.ForgetQueued(nextConnection);
                fixture.SyncStatus.ForgetQueued(nextBatch);
            }
            Assert.IsTrue(fixture.SyncStatus.Queued);
            Assert.IsFalse(fixture.SyncStatus.AllConnectionsQueued);
            Assert.AreEqual(0, fixture.SyncStatus.QueuedConnectionIds.Length);
        }
        finally
        {
            releasePlex.TrySetResult();
            fixture.SyncStatus.ForgetQueued(queueId);
            await import;
        }
        Assert.IsFalse(fixture.SyncStatus.Running);
        Assert.IsFalse(fixture.SyncStatus.Queued);
    }

    [DataTestMethod]
    [DataRow(null)]
    [DataRow("plex")]
    public async Task RequestStaysQueuedUntilItAcquiresTheOperationGateAndCreatesImportRecords(string? connectionId)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        var plexStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releasePlex = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Plex.Read = async ct =>
        {
            plexStarted.TrySetResult();
            await releasePlex.Task.WaitAsync(ct);
            return fixture.Plex.Snapshot;
        };
        var queueId = fixture.SyncStatus.RegisterQueued(connectionId);
        var lease = await fixture.Gate.EnterAsync();
        var import = connectionId is null
            ? fixture.Sync.RefreshAsync(queueId: queueId)
            : fixture.Sync.RefreshConnectionAsync(connectionId, "admin", default, queueId: queueId);
        try
        {
            Assert.IsTrue(fixture.SyncStatus.Queued);
            Assert.IsFalse(fixture.SyncStatus.Running);
            Assert.AreEqual(connectionId is null, fixture.SyncStatus.AllConnectionsQueued);
            CollectionAssert.AreEqual(connectionId is null ? Array.Empty<string>() : new[] { connectionId },
                fixture.SyncStatus.QueuedConnectionIds);
            Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<SyncRun>()).Length);

            lease.Dispose();
            await plexStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.AreEqual(SyncRunStatus.Running, (await fixture.Store.ReadAllAsync<SyncRun>()).Single().Status);
            Assert.IsTrue(fixture.SyncStatus.Running);
            Assert.IsTrue(fixture.SyncStatus.Queued);
            Assert.IsFalse(fixture.SyncStatus.AllConnectionsQueued);
            Assert.AreEqual(0, fixture.SyncStatus.QueuedConnectionIds.Length);
        }
        finally
        {
            lease.Dispose();
            releasePlex.TrySetResult();
            fixture.SyncStatus.ForgetQueued(queueId);
            await import;
        }
        Assert.IsFalse(fixture.SyncStatus.Running);
        Assert.IsFalse(fixture.SyncStatus.Queued);
    }

    [TestMethod]
    public async Task ScheduledImportDoesNotConsumeAManualRequestWaitingToStart()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        var queueId = fixture.SyncStatus.RegisterQueued(null);
        try
        {
            await fixture.Sync.RefreshAsync();

            Assert.AreEqual(SyncRunStatus.Succeeded, (await fixture.Store.ReadAllAsync<SyncRun>()).Single().Status);
            Assert.IsFalse(fixture.SyncStatus.Running);
            Assert.IsTrue(fixture.SyncStatus.Queued);
            Assert.IsTrue(fixture.SyncStatus.AllConnectionsQueued);
        }
        finally
        {
            fixture.SyncStatus.ForgetQueued(queueId);
        }
        Assert.IsFalse(fixture.SyncStatus.Queued);
    }
}
