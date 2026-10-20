using System.ComponentModel.DataAnnotations;
using DavidHome.MediaLibrary.Reporting.Configuration;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class SyncRetentionTests
{
    [TestMethod]
    public void DefaultRetentionIsThirtyDaysAndConfigurationRejectsUnboundedValues()
    {
        Assert.AreEqual(30, new ReportingOptions().SyncHistoryRetentionDays);
        foreach (var days in new[] { 0, -1, 3651 })
        {
            var options = new ReportingOptions { SyncHistoryRetentionDays = days };
            Assert.IsFalse(Validator.TryValidateObject(options, new ValidationContext(options), [], true));
        }
    }

    [DataTestMethod]
    [DataRow(7)]
    [DataRow(30)]
    public async Task RetentionDeletesOnlyExpiredDiagnosticsAndUsesTheConfiguredWindow(int days)
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock, days);
        await fixture.InitializeAsync();
        var cutoff = clock.Now.AddDays(-days);
        await fixture.Store.WriteManyAsync(new[]
        {
            Run("expired", "plex", cutoff.AddSeconds(-1)), Run("boundary", "plex", cutoff), Run("recent", "plex", cutoff.AddDays(1))
        });
        await fixture.Store.WriteAsync(fixture.Movie("plex"));
        await fixture.Store.WriteAsync(new Person { Id = "person", Name = "Person" });
        await fixture.Store.WriteAsync(new PlayEvent { Id = "old-play", StartedAt = cutoff.AddYears(-2) });
        await fixture.Store.WriteAsync(new AuditEntry { Id = "old-audit", At = cutoff.AddYears(-2) });

        Assert.AreEqual(1, await fixture.History.PruneAsync(default));

        CollectionAssert.AreEquivalent(new[] { "boundary", "recent" }, (await fixture.Store.ReadAllAsync<SyncRun>()).Select(run => run.Id).ToArray());
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<SourceItem>()).Length);
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<Person>()).Length);
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<PlayEvent>()).Length);
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<AuditEntry>()).Length);
    }

    [TestMethod]
    public async Task HistoryQueriesApplyFiltersPaginationLatestAndRetentionWithoutInterpolatingInput()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var now = DateTimeOffset.UtcNow;
        await fixture.Store.WriteManyAsync(new[]
        {
            Run("old", "plex", now.AddDays(-40)), Run("one", "plex", now.AddMinutes(-4)),
            Run("two", "jellyfin", now.AddMinutes(-3)), Run("three", "plex", now.AddMinutes(-2)) with { Status = SyncRunStatus.Failed },
            Run("four", "jellyfin", now.AddMinutes(-1))
        });

        var page = await fixture.HistoryStore.ReadPageAsync(null, null, 2, 2, fixture.History.Cutoff, default);
        Assert.AreEqual(4, page.Total);
        CollectionAssert.AreEqual(new[] { "two", "one" }, page.Items.Select(run => run.Id).ToArray());
        var failed = await fixture.HistoryStore.ReadPageAsync("plex", SyncRunStatus.Failed, 1, 20, fixture.History.Cutoff, default);
        Assert.AreEqual("three", failed.Items.Single().Id);
        var latest = await fixture.HistoryStore.LatestAsync(fixture.History.Cutoff, default);
        CollectionAssert.AreEquivalent(new[] { "three", "four" }, latest.Select(run => run.Id).ToArray());
        var injection = await fixture.HistoryStore.ReadPageAsync("' OR 1=1 --", null, 1, 20, fixture.History.Cutoff, default);
        Assert.AreEqual(0, injection.Total);
    }

    [TestMethod]
    public async Task StartupRecoveryMarksUnfinishedImportsWithoutChangingConnectionHealth()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var connection = fixture.Connection("plex");
        await fixture.Store.WriteAsync(connection);
        await fixture.Store.WriteManyAsync(new[]
        {
            Run("queued", "plex", fixture.Now) with { Status = SyncRunStatus.Queued, Stage = SyncRunStage.Queued },
            Run("running", "plex", fixture.Now) with { Status = SyncRunStatus.Running, Stage = SyncRunStage.Saving }
        });

        await fixture.History.RecoverAsync(default);

        var runs = await fixture.Store.ReadAllAsync<SyncRun>();
        Assert.IsTrue(runs.All(run => run.Status == SyncRunStatus.Interrupted && run.FinishedAt.HasValue && run.Remediation.Length > 0));
        Assert.AreEqual(connection.LastSuccessfulSync, (await fixture.Store.ReadAsync<Connection>("plex"))!.LastSuccessfulSync);
        Assert.IsNull((await fixture.Store.ReadAsync<Connection>("plex"))!.Error);
    }

    private static SyncRun Run(string id, string connectionId, DateTimeOffset queuedAt) => new()
    {
        Id = id,
        ConnectionId = connectionId,
        ConnectionName = connectionId,
        BatchId = "test",
        QueuedAt = queuedAt,
        StartedAt = queuedAt,
        FinishedAt = queuedAt.AddSeconds(1),
        Status = SyncRunStatus.Succeeded,
        Stage = SyncRunStage.Completed
    };
}
