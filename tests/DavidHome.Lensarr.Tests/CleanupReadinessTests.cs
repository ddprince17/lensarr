using System.Text.Json;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class CleanupReadinessTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task ClosedParentIsReadyWhileSharedFileChildrenAreBlockedWithoutRawReads()
    {
        await using var fixture = new TestFixture();
        var seed = await TvBrowseFixture.SeedAsync(fixture, 1, 3, unknown: false);
        await fixture.Store.WriteAsync(seed.Episodes[1] with { Files = seed.Episodes[0].Files });
        var rows = await ObserveAsync(fixture, seed.Roots[0]);
        Assert.AreEqual(0L, rows.Flags[seed.Roots[0]]);
        Assert.AreEqual(8L, rows.Flags[seed.Roots[0] + "~tv~0:1"]);
        Assert.AreEqual(8L, rows.Flags[seed.Roots[0] + "~tv~0:2"]);
        Assert.AreEqual(0L, rows.Flags[seed.Roots[0] + "~tv~0:3"]);
        Assert.AreEqual(1, rows.Statements);
    }

    [TestMethod]
    public async Task ScopedReadinessWorkDoesNotGrowWithUnrelatedCatalogOrPlayback()
    {
        await using var fixture = new TestFixture();
        var seed = await TvBrowseFixture.SeedAsync(fixture, 2, 60, unknown: false);
        var before = await ObserveAsync(fixture, seed.Roots[0]);
        await TvBrowseFixture.SeedAsync(fixture, 20, 60, unknown: false);
        await TvBrowseFixture.AddUnrelatedHistoryAsync(fixture, seed, 20, 60);
        var after = await ObserveAsync(fixture, seed.Roots[0]);
        Assert.AreEqual(before.Statements, after.Statements);
        Assert.IsTrue(after.Steps <= before.Steps + 3000, $"Readiness grew from {before.Steps} to {after.Steps} VM steps.");
        TestContext.WriteLine($"Scoped readiness: {before.Steps} -> {after.Steps} VM steps; {after.Statements} SQL statements; {after.Bytes:N0} managed bytes.");
    }

    private static async Task<(Dictionary<string, long> Flags, int Statements, int Steps, long Bytes)> ObserveAsync(TestFixture fixture, string root)
    {
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await using var transaction = connection.BeginTransaction();
        ReportingTvPolicy.Configure(connection, new() { IncludeNeverPlayed = true }, fixture.Now);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "WITH " + ReportingTvPolicy.Cte + "," + ReportingCleanupReadiness.Cte + " SELECT id,flags FROM inventory_flags";
        command.Parameters.AddWithValue("$policyRoots", JsonSerializer.Serialize(new[] { root }));
        command.Parameters.AddWithValue("$libraries", "[]");
        using var observation = new TvQueryObservation(connection);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var result = new Dictionary<string, long>();
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                result.Add(reader.GetString(0), reader.GetInt64(1));
            }
        }
        return (result, observation.Statements, observation.VmSteps, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
