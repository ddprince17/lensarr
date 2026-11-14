using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class CleanupInventoryProjectionTests
{
    [TestMethod]
    public async Task ObservationAndArtworkDoNotRewriteInventoryButFileIdentityDoes()
    {
        await using var fixture = new TestFixture();
        var seed = await TvBrowseFixture.SeedAsync(fixture, 1, 3, unknown: false);
        var source = seed.Episodes[0];
        var before = await FingerprintAsync(fixture, seed.Roots[0]);
        await fixture.Store.WriteAsync(source with { LastObservedAt = fixture.Now.AddHours(1) });
        Assert.AreEqual(before, await FingerprintAsync(fixture, seed.Roots[0]));
        await fixture.Store.WriteAsync(source with { Files = [new("/movies/changed.mkv", 1000)] });
        Assert.AreNotEqual(before, await FingerprintAsync(fixture, seed.Roots[0]));
    }

    [TestMethod]
    public async Task UnchangedRefreshPerformsOneReadAndNoWrites()
    {
        await using var fixture = new TestFixture();
        await TvBrowseFixture.SeedAsync(fixture, 1, 120, unknown: false);
        var snapshot = await fixture.Catalog.ReadAsync();
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await using var transaction = connection.BeginTransaction();
        await using var changes = connection.CreateCommand();
        changes.Transaction = transaction;
        changes.CommandText = "SELECT total_changes()";
        var before = Convert.ToInt64(await changes.ExecuteScalarAsync());
        using (var observation = new TvQueryObservation(connection))
        {
            await ReportingCleanupInventory.RefreshAsync(connection, transaction, snapshot.Titles.Single(), snapshot.Connections, default);
            Assert.AreEqual(1, observation.Statements);
        }
        Assert.AreEqual(before, Convert.ToInt64(await changes.ExecuteScalarAsync()));
    }

    private static async Task<string> FingerprintAsync(TestFixture fixture, string root)
    {
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT fingerprint FROM reporting_cleanup_inventory_state WHERE root=$root";
        command.Parameters.AddWithValue("$root", root);
        return (string)(await command.ExecuteScalarAsync())!;
    }
}
