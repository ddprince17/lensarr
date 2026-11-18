using System.Text.Json;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class CleanupReviewCatchUpTests
{
    [TestMethod]
    public async Task BoundedCatchUpResumesAndLifecycleChangesCannotBeMissedBehindItsCursor()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await SeedLegacyHeadersAsync(fixture, 80);
        var store = new SqliteCleanupReviewStore(fixture.DatabasePath);
        Assert.AreEqual(7, await store.CatchUpAsync(7, fixture.Now, default));
        await using var connection = await OpenAsync(fixture);
        var generation = await ScalarAsync(connection, "SELECT generation FROM cleanup_review_evidence WHERE id=1");
        store = new SqliteCleanupReviewStore(fixture.DatabasePath);
        Assert.AreEqual(7, await store.CatchUpAsync(7, fixture.Now, default));
        Assert.AreEqual(generation, await ScalarAsync(connection, "SELECT generation FROM cleanup_review_evidence WHERE id=1"));
        await fixture.Store.WriteAsync(new CleanupCancellation { Id = "legacy-0079", Revision = 1, RequestedAt = fixture.Now });
        var moved = (await fixture.Store.ReadAsync<CleanupBatch>("legacy-0077"))!;
        await fixture.Store.WriteAsync(moved with { Revision = 2, Status = BatchStatus.Ready, DeleteAfter = fixture.Now.AddHours(-3) });
        await fixture.Store.WriteAsync(Header(fixture, 1000) with { Id = "new-after-highwater", DeleteAfter = fixture.Now.AddDays(100) });
        for (var page = 0; page < 20 && await ScalarAsync(connection, "SELECT done FROM cleanup_review_catchup WHERE id=1") == 0; page++)
        {
            Assert.IsTrue(await store.CatchUpAsync(7, fixture.Now, default) <= 7);
        }
        Assert.AreEqual(1L, await ScalarAsync(connection, "SELECT done FROM cleanup_review_catchup WHERE id=1"));
        Assert.AreEqual(80L, await ScalarAsync(connection, "SELECT count(*) FROM cleanup_review_jobs"));
        Assert.AreEqual(2L, await ScalarAsync(connection, "SELECT revision FROM cleanup_review_jobs WHERE batch='legacy-0077'"));
        Assert.AreEqual(0L, await ScalarAsync(connection, "SELECT count(*) FROM cleanup_review_jobs WHERE batch='legacy-0079'"));
        Assert.AreEqual(0, await store.CatchUpAsync(7, fixture.Now, default));
        Assert.AreEqual(0, await new SqliteCleanupReviewStore(fixture.DatabasePath).CatchUpAsync(7, fixture.Now, default));
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task HeaderPageUsesIndexSeekAndWorkDoesNotGrowWithPreviouslyProcessedHeaders(bool sameDeadline)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await SeedLegacyHeadersAsync(fixture, 100);
        await using var connection = await OpenAsync(fixture);
        if (sameDeadline)
        {
            await using var ties = connection.CreateCommand();
            ties.CommandText = "UPDATE documents SET json=json_set(json,'$.status','waiting','$.deleteAfter',$deadline) WHERE type='CleanupBatch' AND id<'legacy-0090'";
            ties.Parameters.AddWithValue("$deadline", fixture.Now.AddHours(1).ToString("O"));
            await ties.ExecuteNonQueryAsync();
        }
        async Task<int> ObserveAsync(int cursor)
        {
            await using var command = await PageCommandAsync(connection, fixture, cursor);
            var steps = 0;
            raw.sqlite3_progress_handler(connection.Handle, 1, _ =>
            {
                steps++;
                return 0;
            }, null);
            try
            {
                await using var reader = await command.ExecuteReaderAsync();
                var count = 0;
                while (await reader.ReadAsync())
                {
                    count++;
                }
                Assert.AreEqual(7, count);
                return steps;
            }
            finally
            {
                raw.sqlite3_progress_handler(connection.Handle, 0, null, null);
            }
        }
        var early = await ObserveAsync(1);
        var late = await ObserveAsync(79);

        await using var plan = await PageCommandAsync(connection, fixture, 79);
        plan.CommandText = "EXPLAIN QUERY PLAN " + plan.CommandText;
        var details = new List<string>();
        await using var explanation = await plan.ExecuteReaderAsync();
        while (await explanation.ReadAsync())
        {
            details.Add(explanation.GetString(3));
        }
        Console.WriteLine("Catch-up plan: " + string.Join(" | ", details));
        Assert.IsTrue(Math.Abs(late - early) <= 100, $"Seek work grew from {early} to {late} VM instructions.");
        Assert.IsTrue(details.Any(detail => detail.Contains("cleanup_review_waiting", StringComparison.Ordinal)));
        Assert.IsFalse(details.Any(detail => detail.Contains("SCAN documents", StringComparison.Ordinal)));
        Console.WriteLine($"Catch-up header seek: {early}/{late} VM instructions for seven rows; indexed bounded-range merge, no document scan.");
    }

    private static async Task<SqliteCommand> PageCommandAsync(SqliteConnection connection, TestFixture fixture, int cursor)
    {
        await using var deadline = connection.CreateCommand();
        deadline.CommandText = "SELECT julianday(json_extract(json,'$.deleteAfter')) FROM documents WHERE type='CleanupBatch' AND id=$id";
        deadline.Parameters.AddWithValue("$id", $"legacy-{cursor:D4}");
        var exactCursor = await deadline.ExecuteScalarAsync();
        var command = connection.CreateCommand();
        command.CommandText = SqliteCleanupReviewStore.CatchUpPageSql(true);
        command.Parameters.AddWithValue("$phase", "waiting");
        command.Parameters.AddWithValue("$cursorDeadline", exactCursor!);
        command.Parameters.AddWithValue("$cursorId", $"legacy-{cursor:D4}");
        command.Parameters.AddWithValue("$highDeadline", ReportingDb.Date(fixture.Now.AddYears(1)));
        command.Parameters.AddWithValue("$highId", "upper-bound");
        command.Parameters.AddWithValue("$limit", 7);
        return command;
    }

    private static CleanupBatch Header(TestFixture fixture, int index) => new()
    {
        Id = $"legacy-{index:D4}",
        Revision = 1,
        Status = index % 2 == 0 ? BatchStatus.Ready : BatchStatus.Waiting,
        NoticesCompletedAt = fixture.Now.AddHours(index + 1).AddDays(-2),
        DeleteAfter = fixture.Now.AddHours(index + 1),
        NoticeDays = 2,
        Targets = [new() { ItemKey = "synthetic-missing-target" }]
    };

    private static async Task SeedLegacyHeadersAsync(TestFixture fixture, int count)
    {
        await using var connection = await OpenAsync(fixture);
        await using var command = connection.CreateCommand();
        command.CommandText = "DROP TRIGGER cleanup_review_schedule_insert; DROP TRIGGER cleanup_review_schedule_update";
        await command.ExecuteNonQueryAsync();
        await using (var transaction = connection.BeginTransaction())
        {
            command.Transaction = transaction;
            command.CommandText = "INSERT INTO documents(type,id,json,updated_at) VALUES('CleanupBatch',$id,$json,'synthetic')";
            var id = command.Parameters.Add("$id", SqliteType.Text);
            var json = command.Parameters.Add("$json", SqliteType.Text);
            foreach (var index in Enumerable.Range(0, count))
            {
                var batch = Header(fixture, index);
                id.Value = batch.Id;
                json.Value = JsonSerializer.Serialize(batch, ModelJson.Options);
                await command.ExecuteNonQueryAsync();
            }
            transaction.Commit();
        }
        command.Transaction = null;
        command.Parameters.Clear();
        command.CommandText = CleanupReviewSchema.Sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<SqliteConnection> OpenAsync(TestFixture fixture)
    {
        var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        return connection;
    }

    private static async Task<long> ScalarAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }
}
