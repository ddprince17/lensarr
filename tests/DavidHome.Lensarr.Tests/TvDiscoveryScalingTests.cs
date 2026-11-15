using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class TvDiscoveryScalingTests
{
    public TestContext TestContext { get; set; } = null!;
    [TestMethod]
    public async Task ScopedPolicyDiscoveryUsesCompactFactsOnlyForMatchingRootsAndAncestors()
    {
        await using var fixture = new TestFixture();
        var seed = await TvBrowseFixture.SeedAsync(fixture, 2, 120, unknown: false);
        var policy = new CleanupPolicy { IncludeNeverPlayed = true };
        var request = new ListingRequest { TitleKey = seed.Roots[0], PageSize = 12 };
        var before = await ObserveAsync(fixture, request, policy);
        await TvBrowseFixture.SeedAsync(fixture, 40, 120, unknown: false);
        var after = await ObserveAsync(fixture, request, policy);
        TestContext.WriteLine($"Full prepared12row page: {before.Statements}->{after.Statements} SQL; {before.Steps}->{after.Steps} VM; {before.Bytes:N0}->{after.Bytes:N0} managed bytes; {after.Authorizations:N0} authorizer callbacks; {after.SqlBytes:N0} SQL bytes.");
        Assert.AreEqual(before.Statements, after.Statements);
        Assert.IsTrue(after.Steps <= before.Steps + 5000, $"Unrelated catalog grew scoped policy work from {before.Steps} to {after.Steps} steps.");
        Assert.IsTrue(after.Bytes < 4 * 1024 * 1024);
    }

    [TestMethod]
    public async Task PreparedPolicyPagesKeepFixedBatchedReadsAsPageSizeGrows()
    {
        await using var fixture = new TestFixture();
        var seed = await TvBrowseFixture.SeedAsync(fixture, 2, 60, unknown: false);
        var policy = new CleanupPolicy { IncludeNeverPlayed = true };
        var single = await ObserveAsync(fixture, new() { TitleKey = seed.Roots[0], PageSize = 1 }, policy);
        var page = await ObserveAsync(fixture, new() { TitleKey = seed.Roots[0], PageSize = 24 }, policy);
        Assert.AreEqual(single.Statements, page.Statements, "Preparing the page must not add per-row queries.");
        Assert.IsTrue(page.Statements <= 16, $"Prepared discovery used {page.Statements} statements.");
        Assert.IsTrue(page.Bytes < 4 * 1024 * 1024, $"Prepared discovery allocated {page.Bytes} bytes for 24 hits.");
        TestContext.WriteLine($"Prepared 1->24 rows: {single.Statements}->{page.Statements} SQL; {page.Bytes:N0} managed bytes; {page.Authorizations:N0} authorizer callbacks; {page.SqlBytes:N0} SQL bytes.");
    }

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

    private static async Task<(int Statements, int Steps, long Bytes, int Authorizations, long SqlBytes)> ObserveAsync(TestFixture fixture, ListingRequest request, CleanupPolicy? policy = null)
    {
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await ReportingDb.ConfigureAsync(connection, default);
        await using var transaction = connection.BeginTransaction();
        using var observation = new TvQueryObservation(connection);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var page = await ReportingTvDiscovery.ReadAsync(connection, transaction, "episodes", request, policy, default);
        Assert.AreEqual(request.PageSize, page.Items.Length);
        return (observation.Statements, observation.VmSteps, GC.GetAllocatedBytesForCurrentThread() - before, observation.Authorizations, observation.SqlBytes);
    }
}
