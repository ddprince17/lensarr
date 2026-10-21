using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class ListingSafetyTests
{
    [TestMethod]
    public async Task CleanupPagesKeepTheSameEligibilityReasonsAndWarningsAsDestructiveRevalidation()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex") with
        {
            EstimateWatchTime = true,
            HistoryReliableSince = null
        });
        var sources = Enumerable.Range(0, 12).Select(i => fixture.Movie("plex", i.ToString(), i.ToString()) with
        {
            Title = "Title " + i,
            Files = [new($"/movies/{i}/film.mkv", 1000 + i)],
            RuntimeSeconds = 7200
        }).ToArray();
        sources[2].Files = sources[3].Files;
        sources[4].SourceAddedAt = fixture.Now.AddDays(-1);
        await fixture.SeedAsync(sources);
        var snapshot = await fixture.Catalog.ReadAsync();
        var protectedKey = snapshot.Titles.Single(title => title.Title == "Title 1").Key;
        await fixture.Store.WriteAsync(new Protection { Id = "preserve", Name = "Family favourite", ItemKey = protectedKey });
        await fixture.Store.WriteAsync(new UsageCounter { Id = "resume", ConnectionId = "plex", ExternalItemId = "5", ExternalUserId = "someone", HasResumePosition = true });
        await fixture.Store.WriteAsync(new PlayEvent { Id = "recent", ConnectionId = "plex", MediaServerConnectionId = "plex", ExternalItemId = "6", ExternalUserId = "someone", ExternalEventId = "recent", StartedAt = fixture.Now.AddDays(-1), Evidence = EvidenceKind.NativeHistory });
        var policy = new CleanupPolicy { IncludeNeverPlayed = true };
        var expected = (await fixture.Cleanup.PreviewAsync(policy)).ToDictionary(candidate => candidate.Metrics.Item.Key);
        var seen = new HashSet<string>();
        string? cursor = null;
        do
        {
            var page = await fixture.Queries.CleanupAsync(policy, new()
            {
                PageSize = 3,
                ShowBlocked = true,
                Cursor = cursor
            });
            foreach (var candidate in page.Items)
            {
                Assert.IsTrue(seen.Add(candidate.Metrics.Item.Key));
                var match = expected[candidate.Metrics.Item.Key];
                Assert.AreEqual(match.Eligible, candidate.Eligible);
                CollectionAssert.AreEqual(match.Reasons, candidate.Reasons);
                CollectionAssert.AreEqual(match.Warnings, candidate.Warnings);
            }
            cursor = page.NextCursor;
        }
        while (cursor is not null);
        Assert.AreEqual(expected.Count, seen.Count);
        var eligible = await fixture.Queries.CleanupAsync(policy, new()
        {
            PageSize = 100
        });
        CollectionAssert.AreEquivalent(expected.Values.Where(candidate => candidate.Eligible).Select(candidate => candidate.Metrics.Item.Key).ToArray(), eligible.Items.Select(candidate => candidate.Metrics.Item.Key).ToArray());
        var reasonSearch = await fixture.Queries.CleanupAsync(policy, new()
        {
            Search = "Family favourite",
            ShowBlocked = true
        });
        Assert.AreEqual(protectedKey, reasonSearch.Items.Single().Metrics.Item.Key);
    }

    [TestMethod]
    public async Task TitleViewerAndFilePagesAreBoundedWithoutLosingSourceEvidenceOrInventory()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        var source = fixture.Movie("plex") with
        {
            RuntimeSeconds = 7200,
            Files = [.. Enumerable.Range(0, 70).Select(i => new MediaFile($"/movies/film/{i}.mkv", 1000))]
        };
        await fixture.SeedAsync(source);
        await fixture.Store.WriteAsync(new Person { Id = "viewer", Name = "Viewer" });
        await fixture.Store.WriteAsync(new ExternalUser { Id = "account", ConnectionId = "plex", ExternalId = "user", PersonId = "viewer" });
        await fixture.Store.WriteAsync(new PlayEvent { Id = "watch", ConnectionId = "plex", MediaServerConnectionId = "plex", ExternalUserId = "user", ExternalItemId = source.ExternalId, ExternalEventId = "watch", StartedAt = fixture.Now.AddDays(-2), ActiveSeconds = 900 });
        var snapshot = await fixture.Catalog.ReadAsync();
        var key = snapshot.Titles.Single().Key;
        var viewers = await fixture.Queries.ViewersAsync(key, new());
        var expected = fixture.Analytics.Viewers(snapshot, key, new(), fixture.Now).Single();
        Assert.AreEqual(expected.RecordedPlays, viewers.Items.Single().RecordedPlays);
        Assert.AreEqual(expected.WatchHours, viewers.Items.Single().WatchHours);
        var paths = new List<string>();
        string? cursor = null;
        do
        {
            var page = await fixture.Queries.FilesAsync(key, "plex", new()
            {
                PageSize = 12,
                Cursor = cursor
            });
            Assert.IsTrue(page.Items.Length <= 12);
            paths.AddRange(page.Items.Select(file => file.Path));
            cursor = page.NextCursor;
        }
        while (cursor is not null);
        CollectionAssert.AreEqual(source.Files.Select(file => file.Path).ToArray(), paths.ToArray());
    }

    [TestMethod]
    public async Task AllTimePlexReferencesDoNotReplaceEnabledEstimatesOrInflateCombinedHours()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var seed = AnalyticsScalabilityFixture.Create(1, 1);
        seed.Connections[0].ServerIdentity = "server";
        await fixture.Store.CommitAsync(seed.Connections.Select(ModelJson.Change).Concat(seed.Sources.Select(ModelJson.Change))
            .Concat(seed.Identities.Select(ModelJson.Change)).Concat(seed.People.Select(ModelJson.Change)).Concat(seed.Users.Select(ModelJson.Change))
            .Concat(seed.Events.Select(ModelJson.Change)).Append(ModelJson.Change(new ServerWatchTime { Id = "total", ConnectionId = "plex", ServerIdentity = "server", ObservedAt = fixture.Now, Users = [new() { ExternalUserId = "user-0", MovieSeconds = 36000 }] })));
        var person = (await fixture.Queries.PeopleAsync(new())).Items.Single();
        Assert.AreEqual(2 + 300d / 3600, person.WatchHours!.Value, 0.0000001);
        Assert.AreEqual(2, person.WatchTime.EstimatedPlays);
        Assert.AreEqual(10d, person.WatchTime.PlexAllTimeHours);
        await fixture.Store.WriteAsync(seed.Connections[0] with
        {
            EstimateWatchTime = false
        });
        var changed = (await fixture.Queries.PeopleAsync(new())).Items.Single();
        Assert.AreEqual(10 + 300d / 3600, changed.WatchHours!.Value, 0.0000001);
        Assert.AreEqual(1, changed.WatchTime.EstimatedPlays);
    }

    [TestMethod]
    public async Task DocumentHistoryUsesStableTiesAndAppliesViewerAuthorizationBeforePaging()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteManyAsync(Enumerable.Range(0, 45).Select(i => new KeepRequest
        {
            Id = "keep-" + i.ToString("D2"),
            PersonId = i % 2 == 0 ? "own" : "other",
            Reason = "A favourite",
            CreatedAt = fixture.Now
        }));
        var seen = new HashSet<string>();
        string? cursor = null;
        do
        {
            var page = await fixture.Listings.ReadAsync<KeepRequest>(new()
            {
                PageSize = 4,
                Cursor = cursor
            }, "own");
            foreach (var item in page.Items)
            {
                Assert.AreEqual("own", item.PersonId);
                Assert.IsTrue(seen.Add(item.Id));
            }
            cursor = page.NextCursor;
        }
        while (cursor is not null);
        Assert.AreEqual(23, seen.Count);
        var first = await fixture.Listings.ReadAsync<KeepRequest>(new()
        {
            PageSize = 1
        }, "own");
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Listings.ReadAsync<KeepRequest>(new() { PageSize = 1, Cursor = first.NextCursor }, "other"));
    }
}
