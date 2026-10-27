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
                await store.WriteAsync(new AppSettings { Id = "preferences", NoticeDays = 0 });
                await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => store.MutateAsync<AppSettings>("preferences", settings =>
                {
                    settings!.NoticeDays++;
                    return settings;
                })));
            }
            using var reopened = new SqliteReportingStore(Path.Combine(directory, "test.db"));
            await reopened.InitializeAsync();
            Assert.AreEqual(20, (await reopened.ReadAsync<AppSettings>("preferences"))!.NoticeDays);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(directory, true);
        }
    }
}
