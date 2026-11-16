using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;

namespace DavidHome.Lensarr.Tests;

internal static class NoticeBrowserInventory
{
    internal static async Task SeedAsync(string databasePath)
    {
        var seed = AnalyticsScalabilityFixture.Create(1, 10000);
        using var store = new SqliteReportingStore(databasePath);
        var people = Enumerable.Range(0, 1000).Select(index => new Person
        {
            Id = "notice-load-" + index,
            Name = "Unrelated viewer " + index,
            ReportEnabled = true,
            LibraryAccessConfirmed = true,
            AllowedLibraryIds = ["*"]
        });
        var events = Enumerable.Range(0, 100000).Select(index => seed.Events[index % seed.Events.Length] with
        {
            Id = "notice-history-" + index,
            ExternalEventId = "notice-history-" + index,
            StartedAt = AnalyticsScalabilityFixture.Now.AddMinutes(-index)
        });
        await store.CommitAsync(seed.Connections.Select(ModelJson.Change)
            .Concat(seed.Sources.Select(ModelJson.Change))
            .Concat(seed.Identities.Select(ModelJson.Change))
            .Concat(seed.Users.Select(ModelJson.Change))
            .Concat(people.Select(ModelJson.Change))
            .Concat(events.Select(ModelJson.Change)));
    }
}
