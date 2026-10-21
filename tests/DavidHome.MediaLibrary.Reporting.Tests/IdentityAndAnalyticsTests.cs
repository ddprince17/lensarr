using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class IdentityAndAnalyticsTests
{
    [TestMethod]
    public async Task SharedCatalogAndRichHistoryAreCountedOnce()
    {
        await using var f = new TestFixture();
        await f.InitializeAsync();
        var plex = f.Connection("plex");
        var jf = f.Connection("jf", ProviderKind.Jellyfin);
        var tautulli = f.Connection("tautulli", ProviderKind.Tautulli) with
        {
            MediaServerConnectionId = "plex",
            DetailedHistoryFrom = f.Now.AddYears(-3)
        };
        await f.Store.WriteManyAsync([plex, jf, tautulli]);
        var a = f.Movie("plex");
        var b = f.Movie("jf") with
        {
            Files = [new("/media/movies/film/movie.mkv", 1000)]
        };
        await f.SeedAsync(a, b);
        await f.Store.WriteAsync(new Person { Id = "person", Name = "Same person" });
        await f.Store.WriteManyAsync([
            new ExternalUser { Id = "p-user", ConnectionId = "plex", ExternalId = "1", PersonId = "person" },
            new ExternalUser { Id = "t-user", ConnectionId = "tautulli", ExternalId = "22", PersonId = "person" }
        ]);
        var play = new PlayEvent
        {
            Id = "rich",
            ConnectionId = "tautulli",
            MediaServerConnectionId = "plex",
            ExternalItemId = "1",
            ExternalUserId = "22",
            ExternalEventId = "session-1",
            Evidence = EvidenceKind.DetailedSession,
            StartedAt = f.Now.AddDays(-2),
            ActiveSeconds = 3600,
            ProgressPercent = 95
        };
        await f.Store.WriteManyAsync([
            play,
            play with { Id = "imported-again", ActiveSeconds = 3500 },
            play with { Id = "native", ConnectionId = "plex", ExternalUserId = "1", Evidence = EvidenceKind.NativeHistory, ActiveSeconds = null },
            play with { Id = "observed", ConnectionId = "plex", ExternalUserId = "1", Evidence = EvidenceKind.ObservedSession, ExternalEventId = "observed-1" }
        ]);
        await f.Store.WriteAsync(new UsageCounter { Id = "counter", ConnectionId = "jf", ExternalItemId = "1", ExternalUserId = "1", PlayCount = 15, LastPlayedAt = f.Now.AddDays(-2) });
        var snapshot = await f.Catalog.ReadAsync();
        Assert.AreEqual(1, snapshot.Titles.Length);
        Assert.AreEqual(1000L, snapshot.Titles[0].EstimatedBytes);
        Assert.IsTrue(snapshot.Titles[0].SharedAssetsVerified);
        var metric = f.Analytics.Titles(snapshot, new(), f.Now).Single();
        Assert.AreEqual(1, metric.Plays);
        Assert.AreEqual(0, metric.NativeHistoryPlays);
        Assert.AreEqual(1, metric.RecordedPlays);
        Assert.AreEqual(1d, metric.WatchHours);
        Assert.AreEqual(1, metric.UniqueViewers);
        Assert.AreEqual(15, metric.ProviderPlayCount);
        Assert.AreEqual(1, f.Analytics.People(snapshot, new(), f.Now).Single().Plays);
    }

    [TestMethod]
    public async Task FinishedObservationsInAuthoritativeCoverageCannotInflateUnlinkedAccounts()
    {
        await using var f = new TestFixture();
        await f.InitializeAsync();
        await f.Store.WriteManyAsync([
            f.Connection("plex"), f.Connection("tautulli", ProviderKind.Tautulli) with
            { MediaServerConnectionId = "plex", DetailedHistoryFrom = f.Now.AddYears(-1) }
        ]);
        await f.SeedAsync(f.Movie("plex"));
        await f.Store.WriteManyAsync([
            new PlayEvent { Id = "t", ConnectionId = "tautulli", MediaServerConnectionId = "plex", ExternalItemId = "1", ExternalUserId = "42",
                ExternalEventId = "group", Evidence = EvidenceKind.DetailedSession, StartedAt = f.Now.AddDays(-1), ActiveSeconds = 300 },
            new PlayEvent { Id = "p", ConnectionId = "plex", MediaServerConnectionId = "plex", ExternalItemId = "1", ExternalUserId = "1",
                ExternalEventId = "sample", Evidence = EvidenceKind.ObservedSession, StartedAt = f.Now.AddDays(-1), EndedAt = f.Now.AddDays(-1).AddMinutes(5), ActiveSeconds = 300, Finalized = true }
        ]);
        Assert.AreEqual(1, f.Analytics.Titles(await f.Catalog.ReadAsync(), new(), f.Now).Single().Plays);
    }

    [TestMethod]
    public async Task NativeRecordsOutsideImportedWindowRemainSeparateAndHoursStayUnknown()
    {
        await using var f = new TestFixture();
        await f.InitializeAsync();
        await f.Store.WriteManyAsync([
            f.Connection("plex"), f.Connection("tautulli", ProviderKind.Tautulli) with
            { MediaServerConnectionId = "plex", DetailedHistoryFrom = f.Now.AddDays(-90) }
        ]);
        await f.SeedAsync(f.Movie("plex"));
        await f.Store.WriteAsync(new PlayEvent
        {
            Id = "native",
            ConnectionId = "plex",
            MediaServerConnectionId = "plex",
            ExternalItemId = "1",
            ExternalEventId = "old",
            ExternalUserId = "1",
            Evidence = EvidenceKind.NativeHistory,
            StartedAt = f.Now.AddDays(-400)
        });
        var metric = f.Analytics.Titles(await f.Catalog.ReadAsync(), new(), f.Now).Single();
        Assert.AreEqual(0, metric.Plays);
        Assert.AreEqual(1, metric.NativeHistoryPlays);
        Assert.IsNull(metric.WatchHours);
        Assert.AreEqual(1, metric.RecordedPlays);
    }

    [TestMethod]
    public void PreviouslyReviewedIdentitySurvivesMetadataLossAndMergeAliases()
    {
        var a = new SourceItem { Id = "a", Kind = MediaKind.Movie, ProviderIds = new() { ["tmdb"] = "1" } };
        var b = a with
        {
            Id = "b"
        };
        var first = Identity.Reconcile([a, b], [], DateTimeOffset.UtcNow).Single();
        var again = Identity.Reconcile([a with { ProviderIds = [] }, b with { ProviderIds = [] }], [first], DateTimeOffset.UtcNow);
        Assert.AreEqual(1, again.Length);
        Assert.AreEqual(first.Id, again[0].Id);
        var separate = new ContentIdentity { Id = "previous-other", SourceItemIds = ["b"], CreatedAt = DateTimeOffset.UtcNow.AddDays(1) };
        var merged = Identity.Reconcile([a, b], [first with { SourceItemIds = ["a"] }, separate], DateTimeOffset.UtcNow).Single();
        CollectionAssert.Contains(merged.Aliases, "previous-other");
    }

    [TestMethod]
    public void AssetMappingsRespectBoundariesTraversalAndCase()
    {
        var c = new Connection { Id = "p", StorageRoots = [new("/movies", "shared")] };
        Assert.AreEqual("storage:shared:one/file.mkv", AssetIdentity.Key(c, new("/movies/one/file.mkv", 12), out var mapped));
        Assert.IsTrue(mapped);
        Assert.AreEqual("source:p:/movies-other/one.mkv", AssetIdentity.Key(c, new("/movies-other/one.mkv", 12), out mapped));
        Assert.IsFalse(mapped);
        Assert.IsNull(AssetIdentity.Normalize("/movies/../secrets"));
        Assert.IsNull(AssetIdentity.Normalize("https://example.test/stream"));
        c.StorageRoots = [new("C:/Movies", "shared", false)];
        Assert.AreEqual("storage:shared:film/movie.mkv", AssetIdentity.Key(c, new("c:\\movies\\Film\\Movie.MKV", 12), out mapped));
        Assert.IsTrue(mapped);
    }

    [TestMethod]
    public async Task SameContentIdDoesNotProveSharedFilesAndConflictingSizesBlockIdentity()
    {
        await using var f = new TestFixture();
        await f.InitializeAsync();
        await f.Store.WriteManyAsync([f.Connection("p") with { StorageRoots = [] }, f.Connection("j", ProviderKind.Jellyfin) with { StorageRoots = [] }]);
        await f.SeedAsync(f.Movie("p"), f.Movie("j"));
        Assert.IsFalse((await f.Catalog.ReadAsync()).Titles.Single().SharedAssetsVerified);
        await f.Store.WriteManyAsync([f.Connection("p"), f.Connection("j", ProviderKind.Jellyfin)]);
        await f.Store.WriteAsync(f.Movie("j") with
        {
            Files = [new("/movies/film/movie.mkv", 900)]
        });
        Assert.IsFalse((await f.Catalog.ReadAsync()).Titles.Single().SharedAssetsVerified);
    }

    [TestMethod]
    public void PausesSeeksAndSamplingGapsDoNotInflateHours()
    {
        var now = DateTimeOffset.UtcNow;
        var sample = new SessionSample { LastSampleAt = now.AddSeconds(-30), PositionSeconds = 100 };
        Assert.AreEqual(30d, SyncService.ActiveDelta(sample, new("s", "i", "u", 130, false, 10), now));
        Assert.AreEqual(0d, SyncService.ActiveDelta(sample, new("s", "i", "u", 400, false, 10), now));
        Assert.AreEqual(0d, SyncService.ActiveDelta(sample, new("s", "i", "u", 130, true, 10), now));
        Assert.AreEqual(0d, SyncService.ActiveDelta(sample with
        {
            Paused = true
        }, new("s", "i", "u", 130, false, 10), now));
        Assert.AreEqual(0d, SyncService.ActiveDelta(sample with
        {
            LastSampleAt = now.AddMinutes(-5)
        }, new("s", "i", "u", 400, false, 10), now));
    }

    [TestMethod]
    public void PreservationRulesUseGroupsAndKindsWithoutTreatingAnimationAsUniversal()
    {
        var movie = new CatalogTitle { Kind = MediaKind.Movie, Genres = ["Animation"], Ratings = ["PG"] };
        Assert.IsTrue(ProtectionService.Matches(new MetadataRule { Genres = ["Family", "Animation"] }, movie));
        Assert.IsFalse(ProtectionService.Matches(new MetadataRule { Genres = ["Animation"], Kinds = [MediaKind.Series] }, movie));
        Assert.IsFalse(ProtectionService.Matches(new MetadataRule { Match = "all", Genres = ["Animation"], Ratings = ["G"] }, movie));
        Assert.IsFalse(ProtectionService.Matches(new MetadataRule(), movie));
    }
}
