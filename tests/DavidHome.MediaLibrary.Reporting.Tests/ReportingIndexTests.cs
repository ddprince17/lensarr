using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class ReportingIndexTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task PeriodBoundariesMergeAliasesAndConfigurationChangesRetainAnalyticsParity()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var seed = AnalyticsScalabilityFixture.Create(2, 3);
        seed.Users[0].ProviderAccountId = "owner-cloud-id";
        seed.Events[0].ExternalUserId = "owner-cloud-id";
        seed.Events[0].StartedAt = DateTimeOffset.UtcNow.AddDays(-30).AddHours(1);
        seed.Events[1].StartedAt = DateTimeOffset.UtcNow.AddDays(-30).AddHours(-1);
        await SeedAsync(fixture, seed);
        await AssertParityAsync(fixture, 30);
        await fixture.Store.WriteAsync(seed.People[1] with
        {
            MergedIntoId = seed.People[0].Id
        });
        await AssertParityAsync(fixture);
        await fixture.Store.WriteAsync(seed.Connections[0] with
        {
            Enabled = false
        });
        await AssertParityAsync(fixture);
        await fixture.Store.WriteAsync(seed.Connections[0]);
        await fixture.Store.WriteAsync(seed.Sources[0] with
        {
            RuntimeSeconds = 3600
        });
        await AssertParityAsync(fixture);
        await fixture.Store.DeleteAsync<PlayEvent>(seed.Events[0].Id);
        await AssertParityAsync(fixture);
        await fixture.Store.WriteAsync(seed.Counters[0] with
        {
            PlayCount = 9
        });
        await AssertParityAsync(fixture);
    }

    [TestMethod]
    public async Task IndexedPrecedenceMatchesDetailedNativeAndObservedSessionSelection()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var seed = AnalyticsScalabilityFixture.Create(1, 1);
        var now = DateTimeOffset.UtcNow;
        var tautulli = fixture.Connection("tautulli", ProviderKind.Tautulli) with
        {
            MediaServerConnectionId = "plex",
            DetailedHistoryFrom = now.AddDays(-365),
            LastSuccessfulSync = now
        };
        var account = seed.Users[0] with
        {
            Id = "tautulli-user",
            ConnectionId = tautulli.Id
        };
        var rich = seed.Events[0] with
        {
            Id = "rich",
            ConnectionId = tautulli.Id,
            ExternalEventId = "rich",
            SessionGroupId = "group",
            Evidence = EvidenceKind.DetailedSession,
            ActiveSeconds = 180
        };
        var events = seed.Events.Concat([
            rich,
            rich with { Id = "rich-split", ExternalEventId = "split", ActiveSeconds = 240 },
            seed.Events[0] with { Id = "observed-covered", ExternalEventId = "observed", Evidence = EvidenceKind.ObservedSession, ActiveSeconds = 200 },
            seed.Events[0] with { Id = "native-old", ExternalEventId = "old", StartedAt = now.AddDays(-400), EndedAt = null },
            seed.Events[1] with { Id = "jellyfin-measured", ExternalEventId = "measured", Evidence = EvidenceKind.DetailedSession, ActiveSeconds = 120 },
            seed.Events[1] with { Id = "jellyfin-unknown", ExternalEventId = "unknown", StartedAt = now.AddDays(-8), EndedAt = null, ActivityEstimatedSeconds = null }
        ]).ToArray();
        await SeedAsync(fixture, seed with
        {
            Connections = [.. seed.Connections, tautulli],
            Users = [.. seed.Users, account],
            Events = events
        });
        var snapshot = await fixture.Catalog.ReadAsync();
        var expected = AnalyticsService.SelectEvents(snapshot).Select(play => play.Id).Order().ToArray();
        var actual = await fixture.Queries.ActivityAsync("person-0", new()
        {
            PageSize = 100
        });
        CollectionAssert.AreEqual(expected, actual.Items.Select(play => play.Id).Order().ToArray());
        await AssertParityAsync(fixture);
    }

    [TestMethod]
    public async Task RetainedIdentityMapsPlaysAndCountersWhenOneSourceHasDisappeared()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var seed = AnalyticsScalabilityFixture.Create(1, 1);
        await SeedAsync(fixture, seed);
        await fixture.Store.DeleteAsync<SourceItem>(seed.Sources[0].Id);
        await AssertParityAsync(fixture);
    }

    [TestMethod]
    public async Task CursorCannotBeReusedWithDifferentFiltersOrAnotherPersonsHistory()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await SeedAsync(fixture, AnalyticsScalabilityFixture.Create(3, 3));
        var first = await fixture.Queries.PeopleAsync(new()
        {
            PageSize = 1
        });
        var malformed = JsonNode.Parse(Convert.FromBase64String(first.NextCursor!))!;
        malformed["values"] = null;
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Queries.PeopleAsync(new()
        {
            PageSize = 1,
            Cursor = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(malformed))
        }));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Queries.PeopleAsync(new() { PageSize = 1, Search = "Viewer", Cursor = first.NextCursor }));
        var history = await fixture.Queries.ActivityAsync("person-0", new()
        {
            PageSize = 1
        });
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Queries.ActivityAsync("person-1", new() { PageSize = 1, Cursor = history.NextCursor }));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Queries.PeopleAsync(new() { Cursor = "invalid" }));
    }

    [TestMethod]
    public async Task DailySummariesKeepPageAllocationsBoundedWithThirtyThousandPlaybackRecords()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var seed = AnalyticsScalabilityFixture.Create(12, 24);
        var count = 30_000;
        var start = DateTimeOffset.UtcNow.AddDays(-900);
        var plays = Enumerable.Range(0, count).Select(index => seed.Events[0] with
        {
            Id = "scale-" + index.ToString("D6"),
            ExternalEventId = "scale-" + index,
            StartedAt = start.AddDays(index % 900).AddMinutes(index % 60),
            EndedAt = null
        });
        await SeedAsync(fixture, seed);
        await fixture.Store.WriteManyAsync(plays);
        await fixture.Queries.PeopleAsync(new()
        {
            PageSize = 12
        });
        var before = GC.GetTotalAllocatedBytes(true);
        var watch = Stopwatch.StartNew();
        var page = await fixture.Queries.PeopleAsync(new()
        {
            PageSize = 12
        });
        watch.Stop();
        var allocated = GC.GetTotalAllocatedBytes(true) - before;
        Assert.AreEqual(12, page.Items.Length);
        Assert.AreEqual(count + 2, page.Items.Single(person => person.Person.Id == "person-0").RecordedPlays);
        Assert.IsTrue(allocated < 8 * 1024 * 1024, $"A 12-person page allocated {allocated} bytes; raw history must remain in SQLite.");
        Assert.IsTrue(JsonSerializer.Serialize(page, ModelJson.Options).Length < 40_000);
        TestContext.WriteLine($"30,024 records; 12-person page: {watch.Elapsed.TotalMilliseconds:F1} ms, {allocated:N0} managed bytes.");
    }

    [TestMethod]
    public async Task VersionOneDatabaseIsBackfilledWithoutChangingItsDocuments()
    {
        await using var fixture = new TestFixture();
        var seed = AnalyticsScalabilityFixture.Create(2, 2);
        var changes = Changes(seed).ToArray();
        await using (var connection = new SqliteConnection($"Data Source={fixture.DatabasePath}"))
        {
            await connection.OpenAsync();
            await using var schema = connection.CreateCommand();
            schema.CommandText = "CREATE TABLE documents(type TEXT,id TEXT,json TEXT,updated_at TEXT,PRIMARY KEY(type,id)); PRAGMA user_version=1;";
            await schema.ExecuteNonQueryAsync();
            await using var transaction = connection.BeginTransaction();
            foreach (var change in changes)
            {
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "INSERT INTO documents VALUES($type,$id,$json,$at)";
                command.Parameters.AddWithValue("$type", change.Type);
                command.Parameters.AddWithValue("$id", change.Id);
                command.Parameters.AddWithValue("$json", change.Json);
                command.Parameters.AddWithValue("$at", "original");
                await command.ExecuteNonQueryAsync();
            }
            transaction.Commit();
        }
        await fixture.InitializeAsync();
        await AssertParityAsync(fixture);
        await fixture.Store.InitializeAsync(); // Restart is idempotent.
        await using var check = new SqliteConnection($"Data Source={fixture.DatabasePath}");
        await check.OpenAsync();
        await using var query = check.CreateCommand();
        query.CommandText = "SELECT count(*) FROM documents WHERE updated_at='original'";
        Assert.AreEqual(changes.Length, Convert.ToInt32(await query.ExecuteScalarAsync()));
    }

    private static IEnumerable<StoredChange> Changes(LibrarySnapshot seed) => seed.Connections.Select(ModelJson.Change)
        .Concat(seed.Sources.Select(ModelJson.Change)).Concat(seed.Identities.Select(ModelJson.Change)).Concat(seed.People.Select(ModelJson.Change))
        .Concat(seed.Users.Select(ModelJson.Change)).Concat(seed.Events.Select(ModelJson.Change)).Concat(seed.Counters.Select(ModelJson.Change)).Concat(seed.WatchTimes.Select(ModelJson.Change));
    private static Task SeedAsync(TestFixture fixture, LibrarySnapshot seed) => fixture.Store.CommitAsync(Changes(seed));
    private static async Task AssertParityAsync(TestFixture fixture, int? days = null)
    {
        var snapshot = await fixture.Catalog.ReadAsync();
        var expected = fixture.Analytics.People(snapshot, new(), DateTimeOffset.UtcNow, days).ToDictionary(person => person.Person.Id);
        var actual = await fixture.Queries.PeopleAsync(new()
        {
            Days = days,
            PageSize = 100
        });
        Assert.AreEqual(expected.Count, actual.Items.Length);
        foreach (var person in actual.Items)
        {
            var match = expected[person.Person.Id];
            Assert.AreEqual(match.RecordedPlays, person.RecordedPlays);
            Assert.AreEqual(match.ProviderPlayCount, person.ProviderPlayCount);
            Assert.AreEqual(match.WatchHours ?? -1, person.WatchHours ?? -1, 0.0000001);
            Assert.AreEqual(match.UniqueTitles, person.UniqueTitles);
            Assert.AreEqual(match.WatchTime.EstimatedPlays, person.WatchTime.EstimatedPlays);
            Assert.AreEqual(match.WatchTime.MissingDurationPlays, person.WatchTime.MissingDurationPlays);
        }
        var titles = await fixture.Queries.TitlesAsync(new()
        {
            Days = days,
            PageSize = 100
        });
        foreach (var title in fixture.Analytics.Titles(snapshot, new(), DateTimeOffset.UtcNow, days))
        {
            var match = titles.Items.Single(metric => metric.Item.Key == title.Item.Key);
            Assert.AreEqual(title.RecordedPlays, match.RecordedPlays);
            Assert.AreEqual(title.ProviderPlayCount, match.ProviderPlayCount);
            Assert.AreEqual(title.WatchHours ?? -1, match.WatchHours ?? -1, 0.0000001);
            Assert.AreEqual(title.UniqueViewers, match.UniqueViewers);
        }
    }
}
