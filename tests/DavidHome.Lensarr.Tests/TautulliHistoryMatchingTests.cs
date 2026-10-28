using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class TautulliHistoryMatchingTests
{
    [DataTestMethod]
    [DataRow("plex", false)]
    [DataRow("plex", true)]
    [DataRow("tautulli", false)]
    [DataRow("tautulli", true)]
    public async Task ResyncRevalidatesOldUnreturnedHistoryAndClearsAffectedReports(string connectionId, bool missingIdentity)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var original = fixture.Movie("plex", "51502") with { ContentGuid = "plex://movie/original" };
        var replacement = original with { Title = "A replacement film", Year = 2024, ContentGuid = "plex://movie/replacement" };
        var play = History(fixture, original) with { ContentIdentity = missingIdentity ? null : Content(original) };
        await SeedAsync(fixture, connectionId == "plex" ? original : replacement, [play]);
        Assert.AreEqual(1, (await fixture.Queries.TitlesAsync(new())).Items.Single().RecordedPlays);
        fixture.Plex.Snapshot = new() { Items = [replacement], CatalogComplete = true };

        await fixture.Sync.RefreshConnectionAsync(connectionId, "admin", default);

        Assert.IsTrue((await fixture.Store.ReadAsync<PlayEvent>(play.Id))!.ContentIdentityMismatch);
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<PlayEvent>()).Length, "Keep the original history for provenance.");
        await AssertReportsAsync(fixture, 0, null, null);
        Assert.IsTrue((await fixture.Store.ReadAsync<Connection>(connectionId))!.Warnings.Any(warning => warning.Contains("could not be verified")));

        await fixture.Sync.RefreshConnectionAsync(connectionId, "admin", default);
        await AssertReportsAsync(fixture, 0, null, null);

        if (!missingIdentity)
        {
            fixture.Plex.Snapshot = new() { Items = [original], CatalogComplete = true };
            await fixture.Sync.RefreshConnectionAsync("plex", "admin", default);
            Assert.IsFalse((await fixture.Store.ReadAsync<PlayEvent>(play.Id))!.ContentIdentityMismatch);
            await AssertReportsAsync(fixture, 1, 1, play.EndedAt);
        }
    }

    [TestMethod]
    public async Task ResyncKeepsMatchingHistoryAndRejectsAReusedIdWithTheSameDisplayMetadata()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var source = fixture.Movie("plex") with { ContentGuid = "plex://movie/current" };
        var valid = History(fixture, source) with { Id = "valid" };
        var invalid = valid with
        {
            Id = "invalid",
            ExternalEventId = "invalid",
            StartedAt = fixture.Now.AddHours(-2),
            EndedAt = fixture.Now.AddHours(-1),
            ContentIdentity = Content(source) with { Guid = "plex://movie/old-content" }
        };
        await SeedAsync(fixture, source, [valid, invalid]);

        await fixture.Sync.RefreshConnectionAsync("tautulli", "admin", default);

        await AssertReportsAsync(fixture, 1, 1, valid.EndedAt);
        Assert.IsFalse((await fixture.Store.ReadAsync<PlayEvent>(valid.Id))!.ContentIdentityMismatch);
        Assert.IsTrue((await fixture.Store.ReadAsync<PlayEvent>(invalid.Id))!.ContentIdentityMismatch);
        var activity = await fixture.Queries.ActivityAsync("viewer", new());
        CollectionAssert.AreEqual(new[] { valid.Id }, activity.Items.Select(play => play.Id).ToArray());
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task RejectedHistoryRestoresPlexEvidenceWithoutDuplicatingVerifiedSessions(bool matchingDetailedSession)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var source = fixture.Movie("plex") with { ContentGuid = "plex://movie/current" };
        var rejected = History(fixture, source) with { ContentIdentity = Content(source) with { Guid = "plex://movie/old-content" } };
        var native = rejected with
        {
            Id = "native",
            ExternalEventId = "native",
            ConnectionId = "plex",
            ExternalUserId = "42",
            ContentIdentity = null,
            ActiveSeconds = null,
            Evidence = EvidenceKind.NativeHistory
        };
        var observed = native with
        {
            Id = "observed",
            ExternalEventId = "observed",
            Evidence = EvidenceKind.ObservedSession,
            StartedAt = fixture.Now.AddHours(-4),
            EndedAt = fixture.Now.AddHours(-3),
            ActiveSeconds = 3600
        };
        var matching = rejected with { Id = "matching", ExternalEventId = "matching", ContentIdentity = Content(source) };
        await SeedAsync(fixture, source, matchingDetailedSession ? [rejected, native, observed, matching] : [rejected, native, observed]);

        await fixture.Sync.RefreshConnectionAsync("tautulli", "admin", default);

        var snapshot = await fixture.Catalog.ReadAsync();
        var expected = new[] { "observed", matchingDetailedSession ? "matching" : "native" }.Order().ToArray();
        CollectionAssert.AreEqual(expected, AnalyticsService.SelectEvents(snapshot).Select(play => play.Id).Order().ToArray());
        var indexed = await fixture.Queries.ActivityAsync("viewer", new() { PageSize = 100 });
        CollectionAssert.AreEqual(expected, indexed.Items.Select(play => play.Id).Order().ToArray());
        var stats = (await fixture.Queries.TitlesAsync(new())).Items.Single();
        Assert.AreEqual(2, stats.RecordedPlays);
        Assert.AreEqual(matchingDetailedSession ? 2 : 1, stats.Plays);
        Assert.AreEqual(matchingDetailedSession ? 0 : 1, stats.NativeHistoryPlays);
    }

    private static async Task SeedAsync(TestFixture fixture, SourceItem source, PlayEvent[] events)
    {
        await fixture.Store.WriteManyAsync([
            fixture.Connection("plex"),
            fixture.Connection("tautulli", ProviderKind.Tautulli) with
            {
                MediaServerConnectionId = "plex", DetailedHistoryFrom = fixture.Now.AddYears(-5), PlaybackHistoryVersion = 1
            }
        ]);
        await fixture.Store.WriteAsync(new Person { Id = "viewer", Name = "Viewer" });
        await fixture.Store.WriteManyAsync(new[] { "plex", "tautulli" }.Select(connection => new ExternalUser
        {
            Id = Identity.For(connection, "42"),
            ConnectionId = connection,
            ExternalId = "42",
            Name = "Viewer",
            PersonId = "viewer"
        }));
        await fixture.SeedAsync(source);
        await fixture.Store.WriteManyAsync(events);
        fixture.Plex.Snapshot = new() { Items = [source], CatalogComplete = true };
        fixture.Tautulli.Snapshot = new() { DetailedHistoryFrom = fixture.Now.AddDays(-3), PlaybackHistoryVersion = 1 };
    }

    private static PlayEvent History(TestFixture fixture, SourceItem source) => new()
    {
        Id = "history",
        ConnectionId = "tautulli",
        MediaServerConnectionId = "plex",
        ExternalItemId = source.ExternalId,
        ExternalEventId = "history",
        ExternalUserId = "42",
        StartedAt = fixture.Now.AddDays(-100),
        EndedAt = fixture.Now.AddDays(-100).AddHours(1),
        ActiveSeconds = 3600,
        Evidence = EvidenceKind.DetailedSession,
        Title = source.Title,
        ContentIdentity = Content(source)
    };

    private static PlaybackContentIdentity Content(SourceItem source) => new()
    {
        Kind = source.Kind,
        Guid = source.ContentGuid,
        Title = source.Title,
        Year = source.Year
    };

    private static async Task AssertReportsAsync(TestFixture fixture, int plays, double? hours, DateTimeOffset? lastPlayedAt)
    {
        var snapshot = await fixture.Catalog.ReadAsync();
        var memory = fixture.Analytics.Titles(snapshot, new(), fixture.Now).Single();
        var indexed = (await fixture.Queries.TitlesAsync(new())).Items.Single();
        foreach (var stats in new[] { memory, indexed })
        {
            Assert.AreEqual(plays, stats.RecordedPlays);
            Assert.AreEqual(plays == 0 ? 0 : 1, stats.UniqueViewers);
            Assert.AreEqual(hours, stats.WatchHours);
            if (lastPlayedAt.HasValue)
            {
                Assert.IsTrue(Math.Abs((lastPlayedAt.Value - stats.LastPlayedAt!.Value).TotalSeconds) < 0.001);
            }
            else
            {
                Assert.IsNull(stats.LastPlayedAt);
            }
        }
        var viewers = await fixture.Queries.ViewersAsync(indexed.Item.Key, new());
        Assert.AreEqual(plays == 0 ? 0 : 1, viewers.Items.Length);
        Assert.AreEqual(plays == 0 ? 0 : 1, fixture.Analytics.Viewers(snapshot, indexed.Item.Key, new(), fixture.Now).Length);
    }
}
