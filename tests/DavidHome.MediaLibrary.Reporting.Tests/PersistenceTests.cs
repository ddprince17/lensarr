using DavidHome.MediaLibrary.Reporting.Models;
using DavidHome.MediaLibrary.Reporting.Storage.Sqlite;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public class PersistenceTests
{
    [TestMethod]
    public async Task DocumentsPersistAndConcurrentMutationsDoNotLoseUpdates()
    {
        var directory = Path.Combine(Path.GetTempPath(), "media-reporting-tests-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using (var store = new SqliteReportingStore(Path.Combine(directory, "test.db")))
            {
                await store.InitializeAsync();
                await store.WriteAsync(new LocalAccount { Id = "person", Username = "test" });
                await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => store.MutateAsync<LocalAccount>("person", account =>
                {
                    account!.FailedAttempts++;
                    return account;
                })));
            }
            using var reopened = new SqliteReportingStore(Path.Combine(directory, "test.db"));
            await reopened.InitializeAsync();
            Assert.AreEqual(20, (await reopened.ReadAsync<LocalAccount>("person"))!.FailedAttempts);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(directory, true);
        }
    }
}
