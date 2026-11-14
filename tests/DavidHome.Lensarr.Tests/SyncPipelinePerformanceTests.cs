using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
[DoNotParallelize]
public sealed class SyncPipelinePerformanceTests
{
    public TestContext TestContext { get; set; } = null!;

    [DataTestMethod]
    [DataRow(0)]
    [DataRow(3000)]
    public async Task RepeatedFourProviderSyncMeasuresRetainedHistoryWork(int unrelatedEvents)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var seed = AnalyticsScalabilityFixture.Create(12, 24);
        var floor = fixture.Now.AddYears(-1);
        var connections = seed.Connections.Select(connection => connection with
        {
            LastSuccessfulSync = fixture.Now.AddHours(-2),
            DetailedHistoryFrom = connection.Id == "jf" ? floor : null
        }).Concat([
            fixture.Connection("tautulli", ProviderKind.Tautulli) with
            {
                MediaServerConnectionId = "plex", DetailedHistoryFrom = floor, LastSuccessfulSync = fixture.Now.AddHours(-2)
            },
            fixture.Connection("radarr", ProviderKind.Radarr)
        ]).ToArray();
        var retained = Enumerable.Range(0, unrelatedEvents).Select(index => seed.Events[^1] with
        {
            Id = "retained-" + index,
            ExternalEventId = "retained-" + index,
            StartedAt = fixture.Now.AddDays(-30).AddMinutes(-index)
        });
        await fixture.Store.CommitAsync(connections.Select(ModelJson.Change)
            .Concat(seed.Sources.Select(ModelJson.Change)).Concat(seed.Identities.Select(ModelJson.Change))
            .Concat(seed.People.Select(ModelJson.Change)).Concat(seed.Users.Select(ModelJson.Change))
            .Concat(seed.Counters.Select(ModelJson.Change)).Concat(seed.Events.Concat(retained).Select(ModelJson.Change)));
        fixture.Plex.Snapshot = Snapshot(seed, "plex", null);
        fixture.Jellyfin.Snapshot = Snapshot(seed, "jf", floor);
        fixture.Tautulli.Snapshot = new ConnectorSnapshot { DetailedHistoryFrom = floor };
        var log = new RecordingLogger<SqliteReportingStore>();
        using var store = new SqliteReportingStore(fixture.DatabasePath, log);
        var sync = new SyncService(store, new CatalogService(store), fixture.Gate,
            [fixture.Plex, fixture.Jellyfin, fixture.Tautulli, fixture.Radarr], new ReportingRuntime(false), fixture.SyncStatus,
            fixture.History, fixture.SamplingLogger, fixture.Diagnostics);
        // Stabilize canonical aliases and imported profiles before measuring repeated snapshots.
        await sync.RefreshAsync();
        await sync.RefreshAsync();
        log.Messages.Clear();
        var activities = new ConcurrentBag<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source == ReportingActivity.Source,
            Sample = (ref ActivityCreationOptions<ActivityContext> options) => ActivitySamplingResult.AllData,
            ActivityStopped = activities.Add
        };
        ActivitySource.AddActivityListener(listener);
        var watch = Stopwatch.StartNew();
        await sync.RefreshAsync();
        watch.Stop();
        var partitions = activities.Where(activity => activity.OperationName == "reporting.history.partition").ToArray();
        var rewritten = partitions.Sum(activity => Convert.ToInt32(activity.GetTagItem("reporting.events.rewritten")));
        TestContext.WriteLine(JsonSerializer.Serialize(new
        {
            configuration = GetType().Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration,
            debuggerAttached = Debugger.IsAttached,
            unrelatedEvents,
            elapsedMs = watch.Elapsed.TotalMilliseconds,
            partitions = partitions.Length,
            rewrittenEvents = rewritten,
            tvFactPasses = activities.Count(activity => activity.OperationName == "reporting.tv-facts"),
            stages = fixture.SamplingLogger.Messages.TakeLast(20),
            storage = log.Messages
        }));
        Assert.AreEqual(0, partitions.Length, "Unchanged snapshots and coverage edges without crossing observations must not replay retained history.");
        Assert.AreEqual(0, rewritten);
        Assert.AreEqual(0, activities.Count(activity => activity.OperationName == "reporting.tv-facts"));
        Assert.AreEqual(seed.Events.Length + unrelatedEvents, (await fixture.Store.ReadAllAsync<PlayEvent>()).Length);
        var latest = await fixture.HistoryStore.LatestAsync(fixture.History.Cutoff, default);
        Assert.AreEqual(4, latest.Length);
        Assert.AreEqual(1, latest.Select(run => run.BatchId).Distinct().Count());
        Assert.IsTrue(latest.All(run => run.ReportingReady == true));
    }

    private static ConnectorSnapshot Snapshot(LibrarySnapshot seed, string connectionId, DateTimeOffset? floor) => new()
    {
        CatalogComplete = true,
        Items = [.. seed.Sources.Where(source => source.ConnectionId == connectionId).Select(source => source with { })],
        Users = [.. seed.Users.Where(user => user.ConnectionId == connectionId).Select(user => user with { })],
        Events = [.. seed.Events.Where(play => play.ConnectionId == connectionId)],
        Counters = [.. seed.Counters.Where(counter => counter.ConnectionId == connectionId)],
        DetailedHistoryFrom = floor
    };
}
