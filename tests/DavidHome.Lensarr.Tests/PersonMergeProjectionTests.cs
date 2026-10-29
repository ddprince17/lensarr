using System.Diagnostics;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class PersonMergeProjectionTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task MergesReassignSourceHistoryWithoutRewritingUnchangedPlaybackOrUnrelatedSummaries()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var seed = AnalyticsScalabilityFixture.Create(3, 3);
        await SeedAsync(fixture, seed);
        await ProbeAsync(fixture);

        await fixture.Duplicates.MergeAsync("person-0", "person-1", null, "admin", default);

        var writes = await WritesAsync(fixture);
        Assert.AreEqual(0, writes.Count(write => write.Kind is "insert" or "delete"));
        CollectionAssert.AreEquivalent(seed.Events.Where(play => play.ExternalUserId == "user-0").Select(play => play.Id).ToArray(),
            writes.Where(write => write.Kind == "update").Select(write => write.Id).ToArray());
        CollectionAssert.AreEquivalent(new[] { "plex:movie-0", "jf:movie-0" },
            writes.Where(write => write.Kind == "daily").Select(write => write.Id).ToArray());
        var people = (await fixture.Queries.PeopleAsync(new())).Items;
        Assert.AreEqual(2, people.Length);
        Assert.AreEqual(4, people.Single(person => person.Person.Id == "person-1").RecordedPlays);
        Assert.AreEqual(seed.Events.Length, (await fixture.Store.ReadAllAsync<PlayEvent>()).Length);
        await AssertParityAsync(fixture);
    }

    [TestMethod]
    public async Task MergeReevaluatesViewerDependentSourcePrecedenceWithoutReplayingUnrelatedItems()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var seed = AnalyticsScalabilityFixture.Create(3, 3);
        var observed = seed.Events[0] with
        {
            Id = "observed-source",
            ExternalEventId = "observed-source",
            Evidence = EvidenceKind.ObservedSession,
            ActiveSeconds = 180
        };
        var rich = observed with
        {
            Id = "rich-target",
            ExternalEventId = "rich-target",
            ConnectionId = "tautulli",
            ExternalUserId = "rich-user",
            Evidence = EvidenceKind.DetailedSession,
            ActiveSeconds = 240
        };
        seed = seed with
        {
            Connections = [.. seed.Connections, fixture.Connection("tautulli", ProviderKind.Tautulli) with { MediaServerConnectionId = "plex" }],
            Users = [.. seed.Users, new ExternalUser { Id = "rich-account", ConnectionId = "tautulli", ExternalId = "rich-user", PersonId = "person-1", Name = "Viewer 1" }],
            Events = [observed, rich, .. seed.Events.Where(play => play.ExternalUserId == "user-2")]
        };
        await SeedAsync(fixture, seed);
        Assert.AreEqual(1, (await fixture.Queries.ActivityAsync("person-0", new())).Items.Length);
        await ProbeAsync(fixture);

        await fixture.Duplicates.MergeAsync("person-0", "person-1", null, "admin", default);

        var activity = await fixture.Queries.ActivityAsync("person-1", new());
        CollectionAssert.AreEqual(new[] { "rich-target" }, activity.Items.Select(play => play.Id).ToArray());
        var writes = await WritesAsync(fixture);
        CollectionAssert.AreEqual(new[] { "observed-source" }, writes.Where(write => write.Kind == "delete").Select(write => write.Id).ToArray());
        Assert.IsFalse(writes.Any(write => write.Kind == "daily" && write.Id.EndsWith(":movie-2", StringComparison.Ordinal)));
        Assert.AreEqual(seed.Events.Length, (await fixture.Store.ReadAllAsync<PlayEvent>()).Length);
        await AssertParityAsync(fixture);
    }

    [TestMethod]
    public async Task ProfileAndAccountMetadataEditsDoNotReplayPlaybackHistory()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var seed = AnalyticsScalabilityFixture.Create(3, 3);
        await SeedAsync(fixture, seed);
        await ProbeAsync(fixture);

        await fixture.Store.WriteAsync(seed.People[0] with
        {
            Name = "Reviewed viewer",
            NameOverridden = true,
            Email = "reviewed@example.test",
            EmailOverridden = true
        });
        await fixture.Store.WriteAsync(seed.Users[0] with { Name = "Updated provider name", PersonLinkOverridden = true });

        Assert.AreEqual(0, (await WritesAsync(fixture)).Length);
        Assert.AreEqual("Reviewed viewer", (await fixture.Queries.PeopleAsync(new())).Items.Single(person => person.Person.Id == "person-0").Person.Name);
        await AssertParityAsync(fixture);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ProviderAliasChangesReassignAlreadyIndexedPlaybackWithoutRecalculatingIt(bool removeAlias)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var seed = AnalyticsScalabilityFixture.Create(2, 2);
        seed = seed with
        {
            Users = [seed.Users[0] with { ProviderAccountId = removeAlias ? "cloud-user" : null }, .. seed.Users.Skip(1)],
            Events = [.. seed.Events, seed.Events[0] with { Id = "cloud-event", ExternalEventId = "cloud-event", ExternalUserId = "cloud-user" }]
        };
        await SeedAsync(fixture, seed);
        await ProbeAsync(fixture);

        await fixture.Store.WriteAsync(seed.Users[0] with { ProviderAccountId = removeAlias ? null : "cloud-user" });

        var activity = await fixture.Queries.ActivityAsync("person-0", new());
        Assert.AreEqual(!removeAlias, activity.Items.Any(play => play.Id == "cloud-event"));
        var writes = await WritesAsync(fixture);
        Assert.AreEqual(0, writes.Count(write => write.Kind is "insert" or "delete"));
        CollectionAssert.AreEqual(new[] { "cloud-event" }, writes.Where(write => write.Kind == "update").Select(write => write.Id).ToArray());
        await AssertParityAsync(fixture);
    }

    [TestMethod]
    public async Task LargeUnrelatedHistoryDoesNotHaveToBeReplayedForAMerge()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var seed = AnalyticsScalabilityFixture.Create(3, 3);
        const int count = 30_000;
        var unrelated = seed.Events.First(play => play.ConnectionId == "plex" && play.ExternalUserId == "user-2");
        seed = seed with
        {
            Events = [.. seed.Events, .. Enumerable.Range(0, count).Select(index => unrelated with
            {
                Id = "unrelated-" + index,
                ExternalEventId = "unrelated-" + index,
                StartedAt = unrelated.StartedAt.AddMinutes(-index),
                EndedAt = null
            })]
        };
        await SeedAsync(fixture, seed);
        await ProbeAsync(fixture);
        var watch = Stopwatch.StartNew();

        await fixture.Duplicates.MergeAsync("person-0", "person-1", null, "admin", default);

        watch.Stop();
        var writes = await WritesAsync(fixture);
        var reinserted = writes.Count(write => write.Kind == "insert");
        TestContext.WriteLine($"Merge with {seed.Events.Length:N0} stored playback records: {watch.Elapsed.TotalMilliseconds:F1} ms; {reinserted:N0} playback records reinserted.");
        Assert.AreEqual(0, reinserted, "Merging two profiles must not replay unrelated viewing history.");
        Assert.AreEqual(2, writes.Count(write => write.Kind == "update"));
        Assert.IsFalse(writes.Any(write => write.Kind == "daily" && write.Id.EndsWith(":movie-2", StringComparison.Ordinal)));
        Assert.AreEqual(seed.Events.Length, (await fixture.Store.ReadAllAsync<PlayEvent>()).Length);
        await AssertParityAsync(fixture);
    }

    private static Task SeedAsync(TestFixture fixture, LibrarySnapshot seed) => fixture.Store.CommitAsync(seed.Connections.Select(ModelJson.Change)
        .Concat(seed.Sources.Select(ModelJson.Change)).Concat(seed.Identities.Select(ModelJson.Change)).Concat(seed.People.Select(ModelJson.Change))
        .Concat(seed.Users.Select(ModelJson.Change)).Concat(seed.Events.Select(ModelJson.Change)).Concat(seed.Counters.Select(ModelJson.Change)));

    private static async Task ProbeAsync(TestFixture fixture)
    {
        await using var connection = new SqliteConnection($"Data Source={fixture.DatabasePath}");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE projection_writes(kind TEXT,id TEXT);
            CREATE TRIGGER probe_insert AFTER INSERT ON reporting_events BEGIN INSERT INTO projection_writes VALUES('insert',new.id); END;
            CREATE TRIGGER probe_update AFTER UPDATE ON reporting_events BEGIN INSERT INTO projection_writes VALUES('update',new.id); END;
            CREATE TRIGGER probe_delete AFTER DELETE ON reporting_events BEGIN INSERT INTO projection_writes VALUES('delete',old.id); END;
            CREATE TRIGGER probe_daily AFTER DELETE ON reporting_daily BEGIN INSERT INTO projection_writes VALUES('daily',old.server||':'||old.item); END;
            """;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<(string Kind, string Id)[]> WritesAsync(TestFixture fixture)
    {
        await using var connection = new SqliteConnection($"Data Source={fixture.DatabasePath}");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT kind,id FROM projection_writes ORDER BY rowid";
        await using var reader = await command.ExecuteReaderAsync();
        var result = new List<(string Kind, string Id)>();
        while (await reader.ReadAsync())
        {
            result.Add((reader.GetString(0), reader.GetString(1)));
        }
        return [.. result];
    }

    private static async Task AssertParityAsync(TestFixture fixture)
    {
        var snapshot = await fixture.Catalog.ReadAsync();
        var expected = fixture.Analytics.People(snapshot, new(), DateTimeOffset.UtcNow).ToDictionary(person => person.Person.Id);
        var actual = await fixture.Queries.PeopleAsync(new() { PageSize = 100 });
        Assert.AreEqual(expected.Count, actual.Items.Length);
        foreach (var person in actual.Items)
        {
            var match = expected[person.Person.Id];
            Assert.AreEqual(match.RecordedPlays, person.RecordedPlays);
            Assert.AreEqual(match.ProviderPlayCount, person.ProviderPlayCount);
            Assert.AreEqual(match.WatchHours ?? -1, person.WatchHours ?? -1, 0.0000001);
            Assert.AreEqual(match.UniqueTitles, person.UniqueTitles);
        }
    }
}
