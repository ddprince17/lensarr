using System.Text.Json;
using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class CleanupProofQueryPlanTests
{
    public TestContext TestContext { get; set; } = null!;

    [DataTestMethod]
    [DataRow(1)]
    [DataRow(24)]
    [DataRow(96)]
    public async Task RequestedParentsReuseBoundedSelectionInsteadOfRescanningEveryPreparedRow(int size)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var transaction = connection.BeginTransaction();
        await ReportingDb.ExecuteAsync(connection, transaction, """
            CREATE TEMP TABLE prepared_cleanup_rows(
              id TEXT,root TEXT,kind TEXT,level INTEGER,season INTEGER,inventory_flags INTEGER,
              inventory_copies INTEGER,safety_flags INTEGER,own_flags INTEGER,root_flags INTEGER,parent_flags INTEGER);
            """, default);
        await AddRootsAsync(connection, transaction, 0, 128);
        var before = await ObserveAsync(connection, transaction, size);
        await AddRootsAsync(connection, transaction, 128, 512);
        var after = await ObserveAsync(connection, transaction, size);
        CollectionAssert.AreEquivalent(before.Keys, after.Keys);
        Assert.AreEqual(size * 21, after.Keys.Length, "Every requested root and its independent episode flags must be returned.");
        Assert.IsTrue(after.Steps < 600_000, $"Proof flags consumed {after.Steps:N0} VM steps; requested parents must be materialized once.");
        Assert.IsTrue(after.Steps < before.Steps * 5, "Quadrupling unrelated roots must not produce quadratic proof work.");
        TestContext.WriteLine($"{size} requested parents: {before.Steps:N0}->{after.Steps:N0} VM; {after.Keys.Length} exact flags.");
    }

    private static Task AddRootsAsync(SqliteConnection connection, SqliteTransaction transaction, int start, int end) =>
        ReportingDb.ExecuteAsync(connection, transaction, """
            WITH RECURSIVE roots(i) AS (VALUES($start) UNION ALL SELECT i+1 FROM roots WHERE i+1<$end),
              children(j) AS (VALUES(0) UNION ALL SELECT j+1 FROM children WHERE j<20)
            INSERT INTO temp.prepared_cleanup_rows
            SELECT 'root-'||i||CASE WHEN j=0 THEN '' ELSE '-episode-'||j END,'root-'||i,
              CASE WHEN j=0 THEN 'series' ELSE 'episode' END,CASE WHEN j=0 THEN 0 ELSE 2 END,
              0,0,CASE WHEN j=0 THEN 20 ELSE 1 END,0,0,0,0 FROM roots CROSS JOIN children
            """, default, ("$start", start), ("$end", end));

    private static async Task<(string[] Keys, int Steps)> ObserveAsync(SqliteConnection connection, SqliteTransaction transaction, int size)
    {
        var keys = Enumerable.Range(0, size).Select(index => "root-" + index).ToArray();
        await using var command = ReportingDb.Command(connection, transaction, PreparedCleanupPage.PageCte + PreparedCleanupPage.FlagsSql,
            ("$keys", JsonSerializer.Serialize(keys)), ("$libraries", "[]"), ("$unknown", ReportingTvPolicy.UnknownMask));
        using var observation = new TvQueryObservation(connection);
        var result = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            result.Add(reader.GetString(0));
        }
        return ([.. result], observation.VmSteps);
    }
}
