using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class TitleViewerVisibilityTests
{
    [DataTestMethod]
    [DataRow(MediaKind.Movie, null)]
    [DataRow(MediaKind.Movie, 30)]
    [DataRow(MediaKind.Series, null)]
    [DataRow(MediaKind.Series, 30)]
    public async Task ViewerFilteringPrecedesPagingAndMatchesTheTitleCountForTheSelectedPeriod(MediaKind kind, int? days)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteManyAsync([fixture.Connection("plex"), fixture.Connection("jf", ProviderKind.Jellyfin)]);
        var sources = new List<SourceItem>();
        var itemId = kind == MediaKind.Series ? "episode" : "1";
        foreach (var connection in new[] { "plex", "jf" })
        {
            sources.Add(fixture.Movie(connection) with { Kind = kind });
            if (kind == MediaKind.Series)
            {
                sources.Add(fixture.Movie(connection, itemId) with { Kind = MediaKind.Episode, SeriesExternalId = "1", SeasonNumber = 1, EpisodeNumber = 1 });
            }
        }
        await fixture.SeedAsync([.. sources]);
        var people = new[] { "qualified", "native", "old", "short", "missing-duration", "timestamp-only" }
            .Concat(Enumerable.Range(0, 40).Select(index => "counter-only-" + index)).ToArray();
        await fixture.Store.WriteManyAsync(people.Select(id => new Person { Id = id, Name = id }));
        await fixture.Store.WriteManyAsync(people.Select(id => new ExternalUser
        {
            Id = "account-" + id,
            PersonId = id,
            ExternalId = id,
            ConnectionId = id is "native" or "old" ? "plex" : "jf",
            Name = id
        }));
        var qualified = new PlayEvent
        {
            Id = "qualified",
            ConnectionId = "jf",
            MediaServerConnectionId = "jf",
            ExternalItemId = itemId,
            ExternalUserId = "qualified",
            ExternalEventId = "qualified",
            Evidence = EvidenceKind.DetailedSession,
            StartedAt = fixture.Now.AddDays(-2),
            ActiveSeconds = 120
        };
        await fixture.Store.WriteManyAsync([qualified,
            qualified with { Id = "native", ExternalEventId = "native", ConnectionId = "plex", MediaServerConnectionId = "plex", ExternalUserId = "native", ActiveSeconds = null, Evidence = EvidenceKind.NativeHistory },
            qualified with { Id = "old", ExternalEventId = "old", ConnectionId = "plex", MediaServerConnectionId = "plex", ExternalUserId = "old", StartedAt = fixture.Now.AddDays(-400), ActiveSeconds = 3600 },
            qualified with { Id = "short", ExternalEventId = "short", ExternalUserId = "short", ActiveSeconds = 119 },
            qualified with { Id = "missing-duration", ExternalEventId = "missing-duration", ExternalUserId = "missing-duration", ActiveSeconds = null }]);
        await fixture.Store.WriteManyAsync(people.Where(id => id.StartsWith("counter-only-", StringComparison.Ordinal) || id == "timestamp-only")
            .Select(id => new UsageCounter
            {
                Id = "counter-" + id,
                ConnectionId = "jf",
                ExternalItemId = itemId,
                ExternalUserId = id,
                PlayCount = id == "timestamp-only" ? 0 : 50,
                LastPlayedAt = fixture.Now.AddDays(-1)
            }));
        var snapshot = await fixture.Catalog.ReadAsync();
        var title = fixture.Analytics.Titles(snapshot, new(), fixture.Now, days).Single();
        var expected = days is null ? new[] { "qualified", "native", "old" } : ["qualified", "native"];
        var actual = new List<TitleViewerMetrics>();
        string? cursor = null;
        do
        {
            var page = await fixture.Queries.ViewersAsync(title.Item.Key, new() { Days = days, PageSize = 1, Cursor = cursor });
            Assert.AreEqual(1, page.Items.Length, "Hidden zero-play rows must not leave empty pages or create a spurious continuation.");
            Assert.IsTrue(page.Items[0].RecordedPlays > 0);
            actual.AddRange(page.Items);
            cursor = page.NextCursor;
            Assert.AreEqual(actual.Count < expected.Length, page.HasMore);
        }
        while (cursor is not null);

        CollectionAssert.AreEquivalent(expected, actual.Select(viewer => viewer.Id).ToArray());
        Assert.IsNull(actual.Single(viewer => viewer.Id == "native").WatchHours, "A genuine native play remains visible when duration is unknown.");
        var inMemory = fixture.Analytics.Viewers(snapshot, title.Item.Key, new(), fixture.Now, days);
        CollectionAssert.AreEquivalent(expected, inMemory.Select(viewer => viewer.Id).ToArray());
        Assert.AreEqual(expected.Length, title.UniqueViewers);
        var indexedTitle = (await fixture.Queries.TitlesAsync(new() { Days = days })).Items.Single();
        Assert.AreEqual(expected.Length, indexedTitle.UniqueViewers);
        Assert.IsTrue(title.WatchTime.KnownHours > 0, "Measured duration, including short sessions, is retained independently of the viewer display.");
        Assert.AreEqual(5, (await fixture.Store.ReadAllAsync<PlayEvent>()).Length);
        Assert.AreEqual(41, (await fixture.Store.ReadAllAsync<UsageCounter>()).Length);
    }

    [TestMethod]
    public async Task APeriodWithoutRecordedPlaysReturnsAnEmptyViewerPageAndNoContinuation()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var seed = AnalyticsScalabilityFixture.Create(8, 1);
        await fixture.Store.CommitAsync(seed.Connections.Select(ModelJson.Change).Concat(seed.Sources.Select(ModelJson.Change))
            .Concat(seed.Identities.Select(ModelJson.Change)).Concat(seed.People.Select(ModelJson.Change)).Concat(seed.Users.Select(ModelJson.Change))
            .Concat(seed.Events.Select(ModelJson.Change)).Concat(seed.Counters.Select(ModelJson.Change)));
        var page = await fixture.Queries.ViewersAsync("title-0", new() { Days = 1, PageSize = 1 });

        Assert.AreEqual(0, page.Items.Length);
        Assert.IsFalse(page.HasMore);
        Assert.IsNull(page.NextCursor);
        Assert.AreEqual(0, (await fixture.Queries.TitlesAsync(new() { Days = 1 })).Items.Single().UniqueViewers);
        Assert.AreEqual(0, fixture.Analytics.Viewers(seed, "title-0", new(), fixture.Now, 1).Length);
    }
}
