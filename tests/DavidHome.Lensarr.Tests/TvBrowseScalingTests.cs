using System.Diagnostics;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class TvBrowseScalingTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task BrowseUsesFixedStatementsAndIndexedWorkWithoutReadingRawDocumentsOrHistoryJson()
    {
        await using var fixture = new TestFixture();
        var seed = await TvBrowseFixture.SeedAsync(fixture, 8, 120, unknown: false);
        var small = await ObserveAsync(fixture, new() { TitleKey = seed.Roots[0], PageSize = 1 });
        var page = await ObserveAsync(fixture, new() { TitleKey = seed.Roots[0], PageSize = 24 });
        Assert.AreEqual(small.Statements, page.Statements, "Visible rows must not add SQL calls.");
        Assert.IsTrue(page.Statements is > 0 and <= 8, $"Browse executed {page.Statements} statements.");
        await TvBrowseFixture.AddUnrelatedHistoryAsync(fixture, seed, 50, 100);
        var history = await ObserveAsync(fixture, new() { TitleKey = seed.Roots[0], PageSize = 24 });
        Assert.AreEqual(page.Statements, history.Statements);
        Assert.IsTrue(history.Steps <= page.Steps + 2000, $"Unrelated history raised SQLite work from {page.Steps} to {history.Steps} steps.");
        Assert.IsTrue(history.Allocated < 2 * 1024 * 1024, $"A 24-row browse allocated {history.Allocated:N0} bytes.");
        TestContext.WriteLine($"24 rows: {history.Statements} statements, {history.Steps} SQLite VM steps, {history.Allocated:N0} managed bytes, {history.Milliseconds:F1} ms after 5,000 unrelated plays.");
    }

    [TestMethod]
    public async Task RootAndSearchPlansUseMetadataAndMembershipIndexes()
    {
        await using var fixture = new TestFixture();
        var seed = await TvBrowseFixture.SeedAsync(fixture, 12, 60, unknown: false);
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "EXPLAIN QUERY PLAN SELECT id FROM reporting_tv_nodes WHERE root=$root AND kind='episode' AND season=0 ORDER BY episode,id LIMIT 25";
        command.Parameters.AddWithValue("$root", seed.Roots[^1]);
        var plan = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                plan.Add(reader.GetString(3));
            }
        }
        Assert.IsTrue(plan.Any(line => line.Contains("SEARCH", StringComparison.Ordinal) && line.Contains("reporting_tv_nodes_root", StringComparison.Ordinal)));
        var query = new SqliteTvBrowseQueries(fixture.DatabasePath);
        var search = await query.ReadAsync("episodes", null, new() { Search = "Episode 0031", PageSize = 12 }, null, default);
        Assert.AreEqual(12L, search.TotalCount);
        var global = await query.ReadAsync("episodes", null, new(), null, default);
        Assert.AreEqual(720L, global.TotalCount);
    }

    private static async Task<(int Statements, int Steps, long Allocated, double Milliseconds)> ObserveAsync(TestFixture fixture, ListingRequest request)
    {
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await ReportingDb.ConfigureAsync(connection, default);
        await using var transaction = connection.BeginTransaction(deferred: true);
        using var observation = new TvQueryObservation(connection);
        var before = GC.GetTotalAllocatedBytes(true);
        var clock = Stopwatch.StartNew();
        var page = await ReportingTvBrowse.ReadAsync(connection, transaction, "episodes", "0", request, null, default);
        clock.Stop();
        Assert.AreEqual(request.PageSize, page.Items.Length);
        return (observation.Statements, observation.VmSteps, GC.GetTotalAllocatedBytes(true) - before, clock.Elapsed.TotalMilliseconds);
    }
}
