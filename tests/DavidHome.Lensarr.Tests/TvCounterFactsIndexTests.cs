using System.Text.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class TvCounterFactsIndexTests
{
    [DataTestMethod]
    [DataRow("001", "001")]
    [DataRow("1", "1")]
    [DataRow("00000000-0000-0000-0000-000000000001", "00000000000000000000000000000001")]
    [DataRow("copy/:?'", "item/雪:?'001")]
    public async Task IndexedFactsPreserveExactTextCopiesZeroAndUnknownCounters(string connectionId, string externalId)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var source = Source(connectionId, externalId);
        var counters = Enumerable.Range(0, 9).Select(index => Counter(connectionId, externalId, index) with
        {
            PlayCount = index,
            LastPlayedAt = fixture.Now.AddDays(-9 + index),
            HasResumePosition = index == 8
        }).ToArray();
        var wrong = new[]
        {
            Counter(connectionId + "0", externalId, 50), Counter(connectionId, externalId + "0", 51),
            Counter(connectionId == "001" ? "1" : "001", externalId, 52),
            Counter(connectionId, externalId == "001" ? "1" : "001", 53)
        }.Select(counter => counter with { PlayCount = 999, LastPlayedAt = fixture.Now.AddDays(1), HasResumePosition = true });
        await fixture.Store.CommitAsync(new[] { ModelJson.Change(fixture.Connection(connectionId, ProviderKind.Jellyfin)), ModelJson.Change(source),
            ModelJson.Change(new ContentIdentity { Id = "target", Kind = MediaKind.Movie, SourceItemIds = [source.Id] }) }
            .Concat(counters.Concat(wrong).Select(ModelJson.Change)));
        await using var db = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await db.OpenAsync();
        await AssertFactsAsync(db, source.Id, 36, 1, ReportingDb.Date(fixture.Now.AddDays(-1)));
        await using (var nullableKeys = db.CreateCommand())
        {
            nullableKeys.CommandText = """
                WITH outer_keys AS (
                  SELECT key position,json_extract(value,'$.connectionId') connection,json_extract(value,'$.externalItemId') external
                  FROM json_each($keys))
                SELECT (SELECT sum(json_extract(u.json,'$.playCount')) FROM documents u WHERE u.type='UsageCounter'
                  AND json_extract(u.json,'$.connectionId')=+s.connection AND json_extract(u.json,'$.externalItemId')=+s.external)
                FROM outer_keys s ORDER BY position
                """;
            nullableKeys.Parameters.AddWithValue("$keys", JsonSerializer.Serialize(new object[]
            {
                new { connectionId = (string?)null, externalItemId = externalId }, new { connectionId },
                new { connectionId, externalItemId = externalId }
            }));
            await using var results = await nullableKeys.ExecuteReaderAsync();
            Assert.IsTrue(await results.ReadAsync());
            Assert.IsTrue(results.IsDBNull(0));
            Assert.IsTrue(await results.ReadAsync());
            Assert.IsTrue(results.IsDBNull(0));
            Assert.IsTrue(await results.ReadAsync());
            Assert.AreEqual(36, results.GetInt32(0));
        }
        var refreshed = counters.Select(counter => counter with { ObservedAt = fixture.Now.AddMinutes(1) }).ToArray();
        await fixture.Store.WriteManyAsync(refreshed);
        Assert.AreEqual(fixture.Now.AddMinutes(1), (await fixture.Store.ReadAsync<UsageCounter>(counters[0].Id))!.ObservedAt);
        await AssertFactsAsync(db, source.Id, 36, 1, ReportingDb.Date(fixture.Now.AddDays(-1)));
        await fixture.Store.WriteManyAsync(refreshed.Select(counter => counter with { PlayCount = 0, LastPlayedAt = null, HasResumePosition = false }));
        await AssertFactsAsync(db, source.Id, 0, 0, -1e100);
        await fixture.Store.CommitAsync(counters.Select(counter => new StoredChange(nameof(UsageCounter), counter.Id, null)));
        await AssertFactsAsync(db, source.Id, null, 0, -1e100);
    }

    [TestMethod]
    public async Task FactsSeekBothCounterKeysAndDoNotScanUnrelatedFortyThousandCounters()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var source = Source("001", "001");
        await fixture.Store.CommitAsync(new[] { ModelJson.Change(fixture.Connection("001", ProviderKind.Jellyfin)), ModelJson.Change(source),
            ModelJson.Change(new ContentIdentity { Id = "target", Kind = MediaKind.Movie, SourceItemIds = [source.Id] }) }
            .Concat(Enumerable.Range(0, 9).Select(index => ModelJson.Change(Counter("001", "001", index)))));
        var small = await ObserveFactsAsync(fixture);
        await fixture.Store.WriteManyAsync(Enumerable.Range(0, 40473).Select(index => Counter("unrelated", "other-" + index, index)));
        var large = await ObserveFactsAsync(fixture);
        Assert.IsTrue(large <= small + 500, $"Unrelated counters grew facts from {small} to {large} VM steps.");
    }

    [TestMethod]
    public async Task FailedProjectionRollsBackCanonicalFreshnessAndCounterFacts()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var source = Source("001", "001");
        var counter = Counter("001", "001", 0) with { ObservedAt = fixture.Now };
        await fixture.Store.CommitAsync([ModelJson.Change(fixture.Connection("001", ProviderKind.Jellyfin)), ModelJson.Change(source),
            ModelJson.Change(new ContentIdentity { Id = "target", Kind = MediaKind.Movie, SourceItemIds = [source.Id] }), ModelJson.Change(counter)]);
        await using var db = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await db.OpenAsync();
        await using (var fail = db.CreateCommand())
        {
            fail.CommandText = "CREATE TRIGGER synthetic_projection_failure BEFORE UPDATE ON reporting_tv_sources BEGIN SELECT RAISE(ABORT,'synthetic projection failure'); END";
            await fail.ExecuteNonQueryAsync();
        }
        await Assert.ThrowsExceptionAsync<SqliteException>(() => fixture.Store.WriteAsync(counter with
        {
            ObservedAt = fixture.Now.AddHours(1),
            PlayCount = 20,
            LastPlayedAt = fixture.Now,
            HasResumePosition = true
        }));
        Assert.AreEqual(counter, await fixture.Store.ReadAsync<UsageCounter>(counter.Id));
        await AssertFactsAsync(db, source.Id, 1, 0, -1e100);
    }

    private static async Task<long> ObserveFactsAsync(TestFixture fixture)
    {
        await using var db = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await db.OpenAsync();
        await using var transaction = db.BeginTransaction();
        var roots = JsonSerializer.Serialize(new[] { "target" });
        await using var plan = ReportingDb.Command(db, transaction, "EXPLAIN QUERY PLAN " + ReportingTvCatalog.FactsSql, ("$roots", roots));
        var details = new List<string>();
        await using (var reader = await plan.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                details.Add(reader.GetString(3));
            }
        }
        Assert.AreEqual(3, details.Count(detail => detail.Contains("reporting_counter_item (<expr>=? AND <expr>=?)", StringComparison.Ordinal)), string.Join('\n', details));
        using var observation = new SqliteWriteObservation(db);
        await ReportingDb.ExecuteAsync(db, transaction, ReportingTvCatalog.FactsSql, default, ("$roots", roots));
        return observation.VmSteps;
    }

    private static SourceItem Source(string connection, string external) => new()
    {
        Id = Identity.For(connection, external),
        ConnectionId = connection,
        ExternalId = external,
        Kind = MediaKind.Movie,
        Title = "Synthetic target",
        LibraryId = "movies"
    };

    private static UsageCounter Counter(string connection, string item, int user) => new()
    {
        Id = Identity.For("counter", connection, item, user.ToString()),
        ConnectionId = connection,
        ExternalItemId = item,
        ExternalUserId = "user-" + user,
        PlayCount = 1
    };

    private static async Task AssertFactsAsync(SqliteConnection db, string id, int? provider, int resume, double last, SqliteTransaction? transaction = null)
    {
        await using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT provider,resume,last,recorded FROM reporting_tv_sources WHERE id=$id";
        command.Parameters.AddWithValue("$id", id);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.IsTrue(await reader.ReadAsync());
        Assert.AreEqual(provider, reader.IsDBNull(0) ? null : (int?)reader.GetInt32(0));
        Assert.AreEqual(resume, reader.GetInt32(1));
        Assert.AreEqual(last, reader.GetDouble(2), 1e-7);
        Assert.AreEqual(0, reader.GetInt32(3), "Native counters must not create session records.");
    }
}
