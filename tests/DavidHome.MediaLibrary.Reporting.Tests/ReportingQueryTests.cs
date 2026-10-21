using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class ReportingQueryTests
{
    [TestMethod]
    public async Task IndexedMetricsMatchSourceAwareAnalyticsAndSeekAcrossTies()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var seed = AnalyticsScalabilityFixture.Create(8, 12);
        await fixture.Store.CommitAsync(seed.Connections.Select(ModelJson.Change).Concat(seed.Sources.Select(ModelJson.Change))
            .Concat(seed.Identities.Select(ModelJson.Change)).Concat(seed.People.Select(ModelJson.Change)).Concat(seed.Users.Select(ModelJson.Change))
            .Concat(seed.Events.Select(ModelJson.Change)).Concat(seed.Counters.Select(ModelJson.Change)));
        var snapshot = await fixture.Catalog.ReadAsync();
        var expected = fixture.Analytics.People(snapshot, new(), DateTimeOffset.UtcNow).ToDictionary(person => person.Person.Id);
        string? cursor = null;
        var seen = new HashSet<string>();
        do
        {
            var page = await fixture.Queries.PeopleAsync(new()
            {
                PageSize = 3,
                Cursor = cursor
            });
            Assert.IsTrue(page.Items.Length <= 3);
            foreach (var person in page.Items)
            {
                Assert.IsTrue(seen.Add(person.Person.Id));
                var match = expected[person.Person.Id];
                Assert.AreEqual(match.RecordedPlays, person.RecordedPlays);
                Assert.AreEqual(match.ProviderPlayCount, person.ProviderPlayCount);
                Assert.AreEqual(match.WatchHours, person.WatchHours);
                Assert.AreEqual(match.WatchTime.EstimatedPlays, person.WatchTime.EstimatedPlays);
                Assert.AreEqual(match.UniqueTitles, person.UniqueTitles);
            }
            cursor = page.NextCursor;
        }
        while (cursor is not null);
        Assert.AreEqual(expected.Count, seen.Count);
        var titles = await fixture.Queries.TitlesAsync(new()
        {
            PageSize = 20
        });
        var expectedTitles = fixture.Analytics.Titles(snapshot, new(), DateTimeOffset.UtcNow).ToDictionary(title => title.Item.Key);
        Assert.AreEqual(expectedTitles.Count, titles.Items.Length);
        foreach (var title in titles.Items)
        {
            var match = expectedTitles[title.Item.Key];
            Assert.AreEqual(match.RecordedPlays, title.RecordedPlays);
            Assert.AreEqual(match.ProviderPlayCount, title.ProviderPlayCount);
            Assert.AreEqual(match.WatchHours, title.WatchHours);
            Assert.AreEqual(match.UniqueViewers, title.UniqueViewers);
        }
        var activity = await fixture.Queries.ActivityAsync("person-0", new()
        {
            PageSize = 1
        });
        Assert.AreEqual(1, activity.Items.Length);
        Assert.IsTrue(activity.HasMore);
        var next = await fixture.Queries.ActivityAsync("person-0", new()
        {
            PageSize = 1,
            Cursor = activity.NextCursor
        });
        Assert.AreNotEqual(activity.Items[0].Id, next.Items[0].Id);
    }
}
