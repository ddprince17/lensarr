using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class TvQueryObservationTests
{
    [DataTestMethod]
    [DataRow("SELECT json FROM documents")]
    [DataRow("SELECT id FROM documents")]
    [DataRow("SELECT count(*) FROM documents")]
    [DataRow("SELECT json FROM reporting_events")]
    [DataRow("SELECT json_extract(json,'$.value') FROM reporting_events")]
    [DataRow("SELECT e.json AS evidence FROM reporting_events e")]
    [DataRow("WITH evidence AS (SELECT json FROM reporting_events) SELECT * FROM evidence")]
    [DataRow("SELECT json FROM event_evidence")]
    [DataRow("SELECT id FROM document_evidence")]
    public async Task AllocationObservationKeepsRawReadsDenied(string sql)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await SeedAsync(connection);
        using var observation = new TvQueryObservation(connection);
        var before = GC.GetAllocatedBytesForCurrentThread();
        await using (var safe = connection.CreateCommand())
        {
            safe.CommandText = "WITH RECURSIVE n(value) AS (VALUES(1) UNION ALL SELECT value+1 FROM n WHERE value<200) SELECT sum(value) FROM n";
            Assert.AreEqual(20100L, await safe.ExecuteScalarAsync());
        }
        await using var denied = connection.CreateCommand();
        denied.CommandText = sql;
        var failure = await Assert.ThrowsExceptionAsync<SqliteException>(() => denied.ExecuteScalarAsync());
        var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.AreEqual(raw.SQLITE_AUTH, failure.SqliteErrorCode);
        Assert.IsTrue(bytes > 0);
        Assert.IsTrue(observation.Authorizations > 0);
        Assert.AreEqual(1, observation.Statements, "Denied reads must fail during preparation, before a statement runs.");
        Assert.IsTrue(observation.VmSteps > 0);
        Assert.IsTrue(observation.SqlBytes > 0);
    }

    [DataTestMethod]
    [DataRow("SELECT json FROM documents_extra")]
    [DataRow("SELECT json FROM reporting_events_archive")]
    [DataRow("SELECT json_details FROM reporting_events")]
    [DataRow("SELECT json FROM doc")]
    public async Task ExactNameGuardAllowsOtherNormalizedFields(string sql)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await SeedAsync(connection);
        using var observation = new TvQueryObservation(connection);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        Assert.AreEqual("{}", await command.ExecuteScalarAsync());
        Assert.IsTrue(observation.Authorizations > 0);
        Assert.AreEqual(1, observation.Statements);
    }

    [TestMethod]
    public async Task NormalizedReadsRemainAllowedAndRepeatedDisposalRemovesCallbacks()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await SeedAsync(connection);
        for (var iteration = 0; iteration < 3; iteration++)
        {
            var observation = new TvQueryObservation(connection);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            await using var safe = connection.CreateCommand();
            safe.CommandText = "WITH normalized AS (SELECT id FROM reporting_events) SELECT id FROM normalized";
            Assert.AreEqual("event", await safe.ExecuteScalarAsync());
            Assert.IsTrue(observation.Authorizations > 0);
            Assert.AreEqual(1, observation.Statements);
            observation.Dispose();
            observation.Dispose();
            var authorizations = observation.Authorizations;
            await using var released = connection.CreateCommand();
            released.CommandText = "SELECT json FROM documents";
            Assert.AreEqual("{}", await released.ExecuteScalarAsync());
            Assert.AreEqual(authorizations, observation.Authorizations);
            Assert.AreEqual(1, observation.Statements);
        }
    }

    [TestMethod]
    public async Task DisposedGuardDoesNotFollowConnectionBackIntoPool()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var builder = new SqliteConnectionStringBuilder { DataSource = fixture.DatabasePath, Pooling = true };
        await using (var connection = new SqliteConnection(builder.ToString()))
        {
            await connection.OpenAsync();
            using var observation = new TvQueryObservation(connection);
            await using var denied = connection.CreateCommand();
            denied.CommandText = "SELECT json FROM documents";
            await Assert.ThrowsExceptionAsync<SqliteException>(() => denied.ExecuteScalarAsync());
        }
        await using var reused = new SqliteConnection(builder.ToString());
        await reused.OpenAsync();
        await using var allowed = reused.CreateCommand();
        allowed.CommandText = "SELECT count(*) FROM documents";
        Assert.IsTrue(Convert.ToInt64(await allowed.ExecuteScalarAsync()) > 0);
    }

    private static async Task SeedAsync(SqliteConnection connection)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE documents(id TEXT PRIMARY KEY,json TEXT NOT NULL);
            CREATE TABLE reporting_events(id TEXT PRIMARY KEY,json TEXT NOT NULL,json_details TEXT);
            CREATE TABLE documents_extra(json TEXT);
            CREATE TABLE reporting_events_archive(json TEXT);
            CREATE TABLE doc(json TEXT);
            INSERT INTO documents VALUES('document','{}');
            INSERT INTO reporting_events VALUES('event','{}','{}');
            INSERT INTO documents_extra VALUES('{}');
            INSERT INTO reporting_events_archive VALUES('{}');
            INSERT INTO doc VALUES('{}');
            CREATE VIEW event_evidence AS SELECT json FROM reporting_events;
            CREATE VIEW document_evidence AS SELECT id FROM documents;
            """;
        await command.ExecuteNonQueryAsync();
    }
}
