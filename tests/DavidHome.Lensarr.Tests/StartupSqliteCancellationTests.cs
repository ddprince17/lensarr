using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class StartupSqliteCancellationTests
{
    [TestMethod]
    public async Task HostCancellationInterruptsAnExecutingNativePreparationStatement()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        using var stop = new CancellationTokenSource();
        using var cancellation = new ReportingInitializationCancellation(connection, stop.Token);
        connection.CreateFunction("cancel_preparation", () =>
        {
            stop.Cancel();
            return 1;
        });
        await using var command = connection.CreateCommand();
        command.CommandText = "WITH RECURSIVE items(n) AS (SELECT 1 UNION ALL SELECT n+1 FROM items WHERE n<1000000) SELECT sum(cancel_preparation()) FROM items";
        var failure = await Assert.ThrowsExceptionAsync<SqliteException>(() => command.ExecuteScalarAsync());
        Assert.AreEqual(9, failure.SqliteErrorCode);
    }
}
