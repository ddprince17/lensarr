using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class TvDiscoveryScalingTests
{
    [TestMethod]
    public async Task DiscoveryKeepsFixedBatchedReadsWithoutRawCatalogOrHistoryJson()
    {
        await using var fixture = new TestFixture();
        var seed = await TvBrowseFixture.SeedAsync(fixture, 8, 120, unknown: false);
        var small = await ObserveAsync(fixture, new() { TitleKey = seed.Roots[0], PageSize = 1 });
        var page = await ObserveAsync(fixture, new() { TitleKey = seed.Roots[0], PageSize = 24 });
        Assert.AreEqual(small.Statements, page.Statements);
        Assert.IsTrue(page.Statements <= 14, $"Discovery used {page.Statements} statements.");
        await TvBrowseFixture.AddUnrelatedHistoryAsync(fixture, seed, 50, 100);
        var history = await ObserveAsync(fixture, new() { TitleKey = seed.Roots[0], PageSize = 24 });
        Assert.AreEqual(page.Statements, history.Statements);
        Assert.IsTrue(history.Steps <= page.Steps + 3000, $"Unrelated history grew discovery from {page.Steps} to {history.Steps} steps.");
        Assert.IsTrue(history.Bytes < 4 * 1024 * 1024, $"Discovery allocated {history.Bytes} bytes for 24 hits.");
    }

    private static async Task<(int Statements, int Steps, long Bytes)> ObserveAsync(TestFixture fixture, ListingRequest request)
    {
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await ReportingDb.ConfigureAsync(connection, default);
        await using var transaction = connection.BeginTransaction();
        using var observation = new TvQueryObservation(connection);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var page = await ReportingTvDiscovery.ReadAsync(connection, transaction, "episodes", request, null, default);
        Assert.AreEqual(request.PageSize, page.Items.Length);
        return (observation.Statements, observation.VmSteps, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
