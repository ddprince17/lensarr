using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

internal static class PublicNoticeLargeInventory
{
    internal static async Task SeedAsync(TestFixture fixture)
    {
        var seed = AnalyticsScalabilityFixture.Create(1, 10000);
        var people = Enumerable.Range(0, 1000).Select(index => new Person
        {
            Id = "notice-background-person-" + index,
            Name = "Background viewer " + index
        });
        var history = Enumerable.Range(0, 30000).Select(index => seed.Events[0] with
        {
            Id = "notice-background-history-" + index,
            ExternalEventId = "notice-background-history-" + index,
            StartedAt = fixture.Now.AddDays(-30).AddSeconds(-index),
            EndedAt = fixture.Now.AddDays(-30).AddSeconds(-index).AddMinutes(5)
        });
        // Preserve the selected plan's connection configuration, identities and captured recipient preferences.
        await fixture.Store.CommitAsync(seed.Connections.Where(connection => connection.Id != "plex").Select(ModelJson.Change)
            .Concat(seed.Sources.Select(ModelJson.Change)).Concat(seed.Identities.Select(ModelJson.Change))
            .Concat(people.Select(ModelJson.Change)).Concat(history.Select(ModelJson.Change)));
    }
}
