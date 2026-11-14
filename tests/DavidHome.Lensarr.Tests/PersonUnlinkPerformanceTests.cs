using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
[DoNotParallelize]
public sealed class PersonUnlinkPerformanceTests
{
    public TestContext TestContext { get; set; } = null!;

    [DataTestMethod]
    [DataRow(5, 3, 0)]
    [DataRow(100, 100, 30000)]
    public async Task UnlinkMeasuresWaitTransactionProjectionAndOnlyReselectsAffectedHistory(int people, int titles, int unrelatedEvents)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var seed = AnalyticsScalabilityFixture.Create(people, titles);
        var unrelated = seed.Events.Last();
        var plays = seed.Events.Concat(Enumerable.Range(0, unrelatedEvents).Select(i => unrelated with
        {
            Id = "unrelated-" + i,
            ExternalEventId = "unrelated-" + i,
            StartedAt = unrelated.StartedAt.AddMinutes(-i - 10),
            EndedAt = null
        })).ToArray();
        await fixture.Store.CommitAsync(seed.Connections.Select(ModelJson.Change)
            .Concat(seed.Sources.Select(ModelJson.Change)).Concat(seed.Identities.Select(ModelJson.Change))
            .Concat(seed.People.Select(ModelJson.Change)).Concat(seed.Users.Select(ModelJson.Change))
            .Concat(seed.Counters.Select(ModelJson.Change)).Concat(plays.Select(ModelJson.Change)));
        await ProbeAsync(fixture);
        var activities = new ConcurrentBag<KeyValuePair<string, double>>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source == ReportingActivity.Source,
            Sample = (ref ActivityCreationOptions<ActivityContext> options) => ActivitySamplingResult.AllData,
            ActivityStopped = activity => activities.Add(new(activity.OperationName, activity.Duration.TotalMilliseconds))
        };
        ActivitySource.AddActivityListener(listener);
        var watch = Stopwatch.StartNew();
        var separate = await new PersonAccountService(fixture.Store, fixture.Gate).UnlinkAsync(seed.Users[0].Id, "person-0", "admin", default);
        watch.Stop();
        var timings = activities.GroupBy(pair => pair.Key).ToDictionary(group => group.Key, group => Math.Round(group.Sum(pair => pair.Value), 3));
        TestContext.WriteLine(JsonSerializer.Serialize(new { people, titles, unrelatedEvents, totalMs = watch.Elapsed.TotalMilliseconds, timings }));
        Assert.IsTrue(timings.ContainsKey("account.unlink.gate-wait"));
        Assert.IsTrue(timings.ContainsKey("storage.write.wait"));
        Assert.IsTrue(timings.ContainsKey("storage.write.transaction"));
        Assert.IsTrue(timings.ContainsKey("storage.write.projection"));
        Assert.AreEqual(1, activities.Count(pair => pair.Key == "reporting.history.partition"));
        Assert.AreEqual(separate.Id, (await fixture.Store.ReadAsync<ExternalUser>(seed.Users[0].Id))!.PersonId);
        Assert.AreEqual(plays.Length, (await fixture.Store.ReadAllAsync<PlayEvent>()).Length);
        Assert.AreEqual(1, (await fixture.Queries.ActivityAsync(separate.Id, new())).Items.Length);
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT kind,id FROM unlink_writes ORDER BY rowid";
        var writes = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                writes.Add(reader.GetString(0) + ":" + reader.GetString(1));
            }
        }
        CollectionAssert.AreEqual(new[] { "update:" + seed.Events[0].Id }, writes.ToArray(), "Unrelated playback must not be rewritten or reinserted.");
        command.CommandText = "SELECT DISTINCT root FROM unlink_scope_writes ORDER BY root";
        var roots = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                roots.Add(reader.GetString(0));
            }
        }
        CollectionAssert.AreEqual(new[] { "title-0" }, roots.ToArray(), "Account unlink must not refresh unrelated catalog facts.");
    }

    [DataTestMethod]
    [DataRow(0)]
    [DataRow(30000)]
    public async Task ConcurrentUnlinkWaitDoesNotIncludeHeldProviderRead(int unrelatedEvents)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var seed = AnalyticsScalabilityFixture.Create(100, 100);
        var unrelated = seed.Events.Last();
        var events = seed.Events.Concat(Enumerable.Range(0, unrelatedEvents).Select(i => unrelated with
        {
            Id = "unrelated-" + i,
            ExternalEventId = "unrelated-" + i,
            StartedAt = unrelated.StartedAt.AddMinutes(-i - 10),
            EndedAt = null
        })).ToArray();
        await fixture.Store.CommitAsync(seed.Connections.Select(ModelJson.Change)
            .Concat(seed.Sources.Select(ModelJson.Change)).Concat(seed.Identities.Select(ModelJson.Change))
            .Concat(seed.People.Select(ModelJson.Change)).Concat(seed.Users.Select(ModelJson.Change))
            .Concat(seed.Counters.Select(ModelJson.Change)).Concat(events.Select(ModelJson.Change)));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Plex.Read = async ct =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(ct);
            return new ConnectorSnapshot();
        };
        var import = fixture.Sync.RefreshConnectionAsync("plex", "test", default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var timings = new ConcurrentBag<KeyValuePair<string, double>>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source == ReportingActivity.Source,
            Sample = (ref ActivityCreationOptions<ActivityContext> options) => ActivitySamplingResult.AllData,
            ActivityStopped = activity => timings.Add(new(activity.OperationName, activity.Duration.TotalMilliseconds))
        };
        ActivitySource.AddActivityListener(listener);
        try
        {
            var watch = Stopwatch.StartNew();
            var separate = await new PersonAccountService(fixture.Store, fixture.Gate).UnlinkAsync(seed.Users[0].Id, "person-0", "test", default).WaitAsync(TimeSpan.FromSeconds(5));
            watch.Stop();
            Assert.IsFalse(import.IsCompleted);
            TestContext.WriteLine(JsonSerializer.Serialize(new
            {
                scenario = "provider-read-still-held",
                people = 100,
                titles = 100,
                counters = seed.Counters.Length,
                unrelatedEvents,
                unlinkMs = watch.Elapsed.TotalMilliseconds,
                timings = timings.GroupBy(pair => pair.Key).ToDictionary(group => group.Key, group => Math.Round(group.Sum(pair => pair.Value), 3))
            }));
            listener.Dispose();
            release.TrySetResult();
            await import.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.AreEqual(separate.Id, (await fixture.Store.ReadAsync<ExternalUser>(seed.Users[0].Id))!.PersonId);
            Assert.AreEqual(1, (await fixture.Queries.ActivityAsync(separate.Id, new())).Items.Length);
            Assert.AreEqual(events.Length, (await fixture.Store.ReadAllAsync<PlayEvent>()).Length);
        }
        finally
        {
            release.TrySetResult();
        }
    }

    [TestMethod]
    public async Task RemovedSourceStillRefreshesItsRetainedHistoricalRootAfterUnlink()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var seed = AnalyticsScalabilityFixture.Create(2, 2);
        await fixture.Store.CommitAsync(seed.Connections.Select(ModelJson.Change)
            .Concat(seed.Sources.Select(ModelJson.Change)).Concat(seed.Identities.Select(ModelJson.Change))
            .Concat(seed.People.Select(ModelJson.Change)).Concat(seed.Users.Select(ModelJson.Change))
            .Concat(seed.Counters.Select(ModelJson.Change)).Concat(seed.Events.Select(ModelJson.Change)));
        await fixture.Store.DeleteAsync<SourceItem>(seed.Sources[0].Id);
        await ProbeAsync(fixture);
        var separate = await new PersonAccountService(fixture.Store, fixture.Gate).UnlinkAsync(seed.Users[0].Id, "person-0", "admin", default);
        var activity = await fixture.Queries.ActivityAsync(separate.Id, new());
        Assert.AreEqual("title-0", activity.Items.Single().TitleKey);
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT DISTINCT root FROM unlink_scope_writes";
        Assert.AreEqual("title-0", await command.ExecuteScalarAsync());
    }

    [TestMethod]
    public async Task CancellationDuringGateWaitDoesNotCreatePartialLinkOrProfileState()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(new Person { Id = "person", Name = "Viewer" });
        await fixture.Store.WriteManyAsync([
            new ExternalUser { Id = "first", ConnectionId = "plex", ExternalId = "first", PersonId = "person" },
            new ExternalUser { Id = "second", ConnectionId = "plex", ExternalId = "second", PersonId = "person" }
        ]);
        using var held = await fixture.Gate.EnterAsync();
        using var cancellation = new CancellationTokenSource();
        var task = new PersonAccountService(fixture.Store, fixture.Gate).UnlinkAsync("first", "person", "admin", cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => task);
        Assert.AreEqual("person", (await fixture.Store.ReadAsync<ExternalUser>("first"))!.PersonId);
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<Person>()).Length);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<AuditEntry>()).Length);
    }

    private static async Task ProbeAsync(TestFixture fixture)
    {
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE unlink_writes(kind TEXT,id TEXT);
            CREATE TABLE unlink_scope_writes(root TEXT);
            CREATE TRIGGER unlink_scope_update AFTER UPDATE ON reporting_tv_discovery BEGIN INSERT INTO unlink_scope_writes VALUES(new.root); END;
            CREATE TRIGGER unlink_insert AFTER INSERT ON reporting_events BEGIN INSERT INTO unlink_writes VALUES('insert',new.id); END;
            CREATE TRIGGER unlink_update AFTER UPDATE ON reporting_events BEGIN INSERT INTO unlink_writes VALUES('update',new.id); END;
            CREATE TRIGGER unlink_delete AFTER DELETE ON reporting_events BEGIN INSERT INTO unlink_writes VALUES('delete',old.id); END;
            """;
        await command.ExecuteNonQueryAsync();
    }
}
