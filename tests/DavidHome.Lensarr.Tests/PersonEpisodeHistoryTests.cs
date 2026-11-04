using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class PersonEpisodeHistoryTests
{
    [TestMethod]
    public async Task EpisodeRowsRetainExactIdentityRepeatPlaysAndUnknownEvidence()
    {
        await using var fixture = new TestFixture();
        var seriesKey = await SeedAsync(fixture);
        var indexed = await fixture.Queries.ActivityAsync("viewer", new() { PageSize = 100 });
        Assert.AreEqual(10, indexed.Items.Length, "Counters, rejected identities and another person's watches cannot add rows.");
        var rows = indexed.Items.ToDictionary(play => play.Id);
        Assert.AreEqual(seriesKey, rows["first"].TitleKey);
        Assert.AreEqual(Identity.For("plex", "s1e1"), rows["first"].SourceItemId);
        Assert.AreEqual("plex", rows["first"].MediaServerConnectionId);
        Assert.AreEqual("Harbor", rows["first"].SeriesTitle);
        Assert.AreEqual("The crossing", rows["first"].Title);
        Assert.AreEqual(1, rows["first"].SeasonNumber);
        Assert.AreEqual(1, rows["first"].EpisodeNumber);
        Assert.IsNull(rows["first"].ProgressPercent);
        Assert.AreEqual(rows["first"].SourceItemId, rows["repeat"].SourceItemId);
        Assert.AreEqual(100d, rows["repeat"].ProgressPercent);
        Assert.AreNotEqual(rows["first"].StartedAt, rows["repeat"].StartedAt);
        Assert.AreEqual(2, rows["second-season"].SeasonNumber);
        Assert.AreEqual(25d, rows["second-season"].ProgressPercent);
        Assert.AreEqual(0, rows["special"].SeasonNumber);
        Assert.AreEqual(1, rows["special"].EpisodeNumber);
        Assert.IsNull(rows["unknown"].SeasonNumber);
        Assert.IsNull(rows["unknown"].EpisodeNumber);
        Assert.IsNull(rows["unknown"].ProgressPercent);
        Assert.AreEqual(seriesKey, rows["unavailable"].TitleKey);
        Assert.IsNull(rows["unavailable"].SourceItemId);
        Assert.AreEqual(3, rows["unavailable"].SeasonNumber);
        Assert.IsNull(rows["unidentified"].TitleKey);
        Assert.IsNull(rows["unidentified"].SourceItemId);
        Assert.IsNull(rows["unidentified"].Kind);
        Assert.IsNull(rows["unidentified"].SeasonNumber);
        Assert.IsNull(rows["historical"].SourceItemId);
        Assert.IsNull(rows["historical"].TitleKey);
        Assert.AreEqual(MediaKind.Episode, rows["historical"].Kind);
        Assert.AreEqual("Archived episode", rows["historical"].Title);
        Assert.AreEqual("Harbor", rows["historical"].SeriesTitle);
        Assert.AreEqual(4, rows["historical"].SeasonNumber);
        Assert.AreEqual(8, rows["historical"].EpisodeNumber);
        Assert.AreEqual("jf", rows["independent-server"].MediaServerConnectionId);
        Assert.IsTrue(rows.Values.All(play => !play.Qualified && play.WatchTime.Hours is null));

        var calculated = new PersonActivityService(fixture.Analytics)
            .Calculate(await fixture.Catalog.ReadAsync(), "viewer", new(), fixture.Now, pageSize: 100);
        foreach (var row in calculated.Activity.Items)
        {
            var actual = rows[row.Id];
            Assert.AreEqual(row.TitleKey, actual.TitleKey);
            Assert.AreEqual(row.SourceItemId, actual.SourceItemId);
            Assert.AreEqual(row.Title, actual.Title);
            Assert.AreEqual(row.SeriesTitle, actual.SeriesTitle);
            Assert.AreEqual(row.Kind, actual.Kind);
            Assert.AreEqual(row.SeasonNumber, actual.SeasonNumber);
            Assert.AreEqual(row.EpisodeNumber, actual.EpisodeNumber);
            Assert.AreEqual(row.ProgressPercent, actual.ProgressPercent);
        }
    }

    [TestMethod]
    public async Task SeriesAndPersonFiltersApplyBeforePagingAndCannotReuseOtherScopeCursors()
    {
        await using var fixture = new TestFixture();
        var seriesKey = await SeedAsync(fixture);
        var request = new ListingRequest { TitleKey = seriesKey, PageSize = 2 };
        var ids = new List<string>();
        string? cursor = null;
        do
        {
            var page = await fixture.Queries.ActivityAsync("viewer", request with { Cursor = cursor });
            Assert.IsTrue(page.Items.Length <= 2);
            Assert.IsTrue(page.Items.All(play => play.TitleKey == seriesKey));
            ids.AddRange(page.Items.Select(play => play.Id));
            Assert.IsTrue(ids.Count <= 7);
            cursor = page.NextCursor;
        }
        while (cursor is not null);
        CollectionAssert.AreEquivalent(new[] { "first", "repeat", "second-season", "special", "unknown", "unavailable", "independent-server" }, ids.ToArray());
        var first = await fixture.Queries.ActivityAsync("viewer", request);
        var next = request with { Cursor = first.NextCursor };
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Queries.ActivityAsync("viewer", next with { TitleKey = null }));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Queries.ActivityAsync("other", next));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Queries.ActivityAsync("viewer", next with { Days = 30 }));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Queries.ActivityAsync("viewer", next with { MediaServerId = "plex" }));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Queries.ActivityAsync("viewer", next with { PageSize = 3 }));
        var scoped = await fixture.Queries.ActivityAsync("viewer", request with { MediaServerId = "jf" });
        Assert.AreEqual("independent-server", scoped.Items.Single().Id);
        var other = await fixture.Queries.ActivityAsync("other", request);
        Assert.AreEqual("other-viewer", other.Items.Single().Id);
    }

    [TestMethod]
    public async Task ExactEpisodeHistoryIsFilteredBeforePagingPastNewerUnrelatedEpisodes()
    {
        await using var fixture = new TestFixture();
        var seriesKey = await SeedAsync(fixture);
        await fixture.Store.WriteManyAsync(Enumerable.Range(0, 30).Select(index => new PlayEvent
        {
            Id = "newer-" + index,
            ExternalEventId = "newer-" + index,
            ConnectionId = "plex",
            MediaServerConnectionId = "plex",
            ExternalUserId = "1",
            ExternalItemId = "s2e1",
            Evidence = EvidenceKind.NativeHistory,
            StartedAt = fixture.Now.AddMinutes(-index)
        }));
        var root = await fixture.Queries.ActivityAsync("viewer", new() { TitleKey = seriesKey });
        Assert.AreEqual(24, root.Items.Length);
        Assert.IsTrue(root.Items.All(play => play.Id.StartsWith("newer-", StringComparison.Ordinal)));
        var request = new ListingRequest { TitleKey = seriesKey, SourceItemId = Identity.For("plex", "s1e1"), PageSize = 1 };
        var first = await fixture.Queries.ActivityAsync("viewer", request);
        Assert.AreEqual("repeat", first.Items.Single().Id);
        Assert.IsTrue(first.HasMore);
        var next = request with { Cursor = first.NextCursor };
        var last = await fixture.Queries.ActivityAsync("viewer", next);
        Assert.AreEqual("first", last.Items.Single().Id);
        Assert.IsFalse(last.HasMore);
        Assert.IsNull(last.NextCursor);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Queries.ActivityAsync("viewer", next with { SourceItemId = null }));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Queries.ActivityAsync("viewer", next with { SourceItemId = Identity.For("plex", "s2e1") }));
        var differentServer = await fixture.Queries.ActivityAsync("viewer", request with { MediaServerId = "jf" });
        Assert.AreEqual(0, differentServer.Items.Length);
        var missingSource = await fixture.Queries.ActivityAsync("viewer", request with { SourceItemId = "missing" });
        Assert.AreEqual(0, missingSource.Items.Length);
        var differentTitle = await fixture.Queries.ActivityAsync("viewer", request with { TitleKey = "another-series" });
        Assert.AreEqual(0, differentTitle.Items.Length);
        var otherPerson = await fixture.Queries.ActivityAsync("other", request);
        Assert.AreEqual("other-viewer", otherPerson.Items.Single().Id);

        var membership = new[] { Identity.For("plex", "s1e1"), Identity.For("plex", "s0e1") };
        var groupRequest = request with { SourceItemId = null };
        var group = await fixture.Queries.ActivityForSourcesAsync("viewer", groupRequest, membership);
        Assert.AreEqual("repeat", group.Items.Single().Id);
        var groupNext = groupRequest with { Cursor = group.NextCursor };
        var reordered = await fixture.Queries.ActivityForSourcesAsync("viewer", groupNext, membership.Reverse().ToArray());
        Assert.AreEqual("first", reordered.Items.Single().Id);
        var final = await fixture.Queries.ActivityForSourcesAsync("viewer", groupRequest with { Cursor = reordered.NextCursor }, membership);
        Assert.AreEqual("special", final.Items.Single().Id);
        Assert.IsFalse(final.HasMore);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Queries.ActivityForSourcesAsync("viewer", groupNext, [membership[0]]));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Queries.ActivityForSourcesAsync("viewer", groupRequest, [membership[0], "missing"]));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Queries.ActivityForSourcesAsync("viewer", groupRequest, [Identity.For("plex", "movie")]));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Queries.ActivityForSourcesAsync("viewer", groupRequest with { MediaServerId = "jf" }, membership));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Queries.ActivityForSourcesAsync("viewer", groupRequest with { TitleKey = null }, membership));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Queries.ActivityForSourcesAsync("viewer", groupRequest, []));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Queries.ActivityForSourcesAsync("viewer", groupRequest, Enumerable.Repeat(membership[0], 201).ToArray()));
    }

    private static async Task<string> SeedAsync(TestFixture fixture)
    {
        await fixture.InitializeAsync();
        await fixture.Store.WriteManyAsync([fixture.Connection("plex"), fixture.Connection("jf", ProviderKind.Jellyfin)]);
        var series = fixture.Movie("plex", "show") with { Kind = MediaKind.Series, Title = "Harbor", Files = [] };
        var episode = series with
        {
            Id = Identity.For("plex", "s1e1"),
            ExternalId = "s1e1",
            Kind = MediaKind.Episode,
            SeriesExternalId = "show",
            SeriesTitle = "Harbor",
            Title = "The crossing",
            SeasonNumber = 1,
            EpisodeNumber = 1
        };
        await fixture.SeedAsync(series, episode,
            episode with { Id = Identity.For("plex", "s2e1"), ExternalId = "s2e1", SeasonNumber = 2 },
            episode with { Id = Identity.For("plex", "s0e1"), ExternalId = "s0e1", SeasonNumber = 0 },
            episode with { Id = Identity.For("plex", "unknown"), ExternalId = "unknown", SeasonNumber = null, EpisodeNumber = null },
            episode with { Id = Identity.For("plex", "unavailable"), ExternalId = "unavailable", SeasonNumber = 3, Available = false },
            series with { Id = Identity.For("jf", "show"), ConnectionId = "jf" },
            episode with { Id = Identity.For("jf", "s1e1"), ConnectionId = "jf" },
            fixture.Movie("plex", "movie", "456"));
        await fixture.Store.WriteManyAsync([new Person { Id = "viewer", Name = "Viewer" }, new Person { Id = "other", Name = "Other" }]);
        await fixture.Store.WriteManyAsync([
            new ExternalUser { Id = "plex-user", ConnectionId = "plex", ExternalId = "1", PersonId = "viewer" },
            new ExternalUser { Id = "jf-user", ConnectionId = "jf", ExternalId = "1", PersonId = "viewer" },
            new ExternalUser { Id = "other-user", ConnectionId = "plex", ExternalId = "2", PersonId = "other" }
        ]);
        var first = new PlayEvent
        {
            Id = "first",
            ExternalEventId = "first",
            ConnectionId = "plex",
            MediaServerConnectionId = "plex",
            ExternalUserId = "1",
            ExternalItemId = "s1e1",
            Evidence = EvidenceKind.NativeHistory,
            StartedAt = fixture.Now.AddDays(-6)
        };
        await fixture.Store.WriteManyAsync([
            first,
            first with { Id = "repeat", ExternalEventId = "repeat", StartedAt = fixture.Now.AddDays(-5), ProgressPercent = 100 },
            first with { Id = "second-season", ExternalEventId = "second-season", ExternalItemId = "s2e1", ProgressPercent = 25 },
            first with { Id = "special", ExternalEventId = "special", ExternalItemId = "s0e1", ProgressPercent = 90 },
            first with { Id = "unknown", ExternalEventId = "unknown", ExternalItemId = "unknown", ProgressPercent = 101 },
            first with { Id = "unavailable", ExternalEventId = "unavailable", ExternalItemId = "unavailable" },
            first with { Id = "unidentified", ExternalEventId = "unidentified", ExternalItemId = "missing", Title = "Unidentified playback" },
            first with
            {
                Id = "historical", ExternalEventId = "historical", ExternalItemId = "archive",
                ContentIdentity = new() { Kind = MediaKind.Episode, Title = "Archived episode", SeriesTitle = "Harbor", SeasonNumber = 4, EpisodeNumber = 8 }
            },
            first with { Id = "movie", ExternalEventId = "movie", ExternalItemId = "movie" },
            first with { Id = "rejected", ExternalEventId = "rejected", ContentIdentityMismatch = true },
            first with { Id = "other-viewer", ExternalEventId = "other-viewer", ExternalUserId = "2" },
            first with { Id = "independent-server", ExternalEventId = "independent-server", ConnectionId = "jf", MediaServerConnectionId = "jf" }
        ]);
        await fixture.Store.WriteAsync(new UsageCounter { Id = "counter", ConnectionId = "plex", ExternalItemId = "show", ExternalUserId = "1", PlayCount = 999 });
        return (await fixture.Catalog.ReadAsync()).Titles.Single(title => title.Kind == MediaKind.Series).Key;
    }
}
