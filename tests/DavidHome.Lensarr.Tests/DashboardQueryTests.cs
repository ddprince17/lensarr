using System.Diagnostics;
using System.Text.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class DashboardQueryTests
{
    public TestContext TestContext { get; set; } = null!;

    [DataTestMethod]
    [DataRow(null, true)]
    [DataRow(1, true)]
    [DataRow(30, true)]
    [DataRow(365, true)]
    [DataRow(null, false)]
    [DataRow(30, false)]
    public async Task IndexedOverviewMatchesSnapshotAnalyticsAcrossPeriodsAndEstimateSettings(int? days, bool estimates)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var seed = AnalyticsScalabilityFixture.Create(8, 12);
        seed.Users[0].ProviderAccountId = "cloud-owner";
        seed.People[1].MergedIntoId = seed.People[0].Id;
        var first = seed.Events[0] with { ExternalUserId = "cloud-owner", StartedAt = fixture.Now.AddDays(-2) };
        var events = seed.Events.Skip(1).Concat([
            first,
            first with { Id = "measured", ExternalEventId = "measured", ActiveSeconds = 7200, Evidence = EvidenceKind.DetailedSession, StartedAt = fixture.Now.AddHours(-2) },
            first with { Id = "zero", ExternalEventId = "zero", ActiveSeconds = 0, StartedAt = fixture.Now.AddHours(-3) },
            first with { Id = "invalid", ExternalEventId = "invalid", ActiveSeconds = -1, StartedAt = fixture.Now.AddHours(-4) },
            first with { Id = "old", ExternalEventId = "old", StartedAt = fixture.Now.AddDays(-400) },
            first with { Id = "boundary-before", ExternalEventId = "boundary-before", StartedAt = fixture.Now.AddDays(-30).AddHours(-1) },
            first with { Id = "boundary-after", ExternalEventId = "boundary-after", StartedAt = fixture.Now.AddDays(-30).AddHours(1) },
            first with { Id = "unavailable", ExternalEventId = "unavailable", ExternalItemId = "missing", ActiveSeconds = 1800 },
            first with { Id = "unmapped-person", ExternalEventId = "unmapped-person", ExternalUserId = "unknown" }
        ]).ToArray();
        var connections = seed.Connections.Select(c => c with { ServerIdentity = c.Id, EstimateWatchTime = estimates }).ToArray();
        var totals = new ServerWatchTime
        {
            Id = "plex-total",
            ConnectionId = "plex",
            ServerIdentity = "plex",
            ObservedAt = fixture.Now,
            Users = [new() { ExternalUserId = "cloud-owner", MovieSeconds = 36000, SeriesSeconds = 7200 },
                new() { ExternalUserId = "unlinked-server-account", MovieSeconds = 1800 }]
        };
        await SeedAsync(fixture, seed with { Connections = connections, Events = events, WatchTimes = [totals] });

        var snapshot = await fixture.Catalog.ReadAsync();
        var titles = fixture.Analytics.Titles(snapshot, new(), fixture.Now, days);
        var people = fixture.Analytics.People(snapshot, new(), fixture.Now, days);
        var selected = AnalyticsService.SelectEvents(snapshot);
        var index = AnalyticsService.ItemTitleMap(snapshot);
        var current = titles.Select(t => t.Item.Key).ToHashSet();
        var currentEvents = selected.Where(e => days is null || e.StartedAt >= fixture.Now.AddDays(-days.Value))
            .Where(e => current.Contains(index.GetValueOrDefault(Identity.For(e.MediaServerConnectionId, e.ExternalItemId)) ?? "")).ToArray();
        var actual = await fixture.Queries.DashboardAsync(days, "person-0", true);

        Assert.AreEqual(titles.Count(t => t.Item.Kind == MediaKind.Movie), actual.Movies);
        Assert.AreEqual(titles.Count(t => t.Item.Kind == MediaKind.Series), actual.Series);
        Assert.AreEqual(titles.Sum(t => t.Plays), actual.Plays);
        Assert.AreEqual(titles.Sum(t => t.NativeHistoryPlays), actual.NativeHistoryPlays);
        Assert.AreEqual(titles.SelectMany(t => t.ViewerIds).Distinct().Count(), actual.UniqueViewers);
        Assert.AreEqual(currentEvents.Length, actual.Sessions);
        Assert.AreEqual(currentEvents.Count(e => e.ActiveSeconds.HasValue), actual.MeasuredSessions);
        AssertWatch(WatchTimeService.Calculate(snapshot, selected, fixture.Now, days), actual.WatchTime);
        AssertWatch(people.Single(p => p.Person.Id == "person-0").WatchTime, actual.Personal!.WatchTime);
        Assert.AreEqual(Math.Min(6, titles.Length), actual.TopTitles.Length);
        Assert.AreEqual(Math.Min(5, people.Length), actual.TopPeople.Length);
        CollectionAssert.AreEquivalent(people.OrderByDescending(p => p.WatchHours).ThenByDescending(p => p.RecordedPlays)
            .ThenByDescending(p => p.ProviderPlayCount).Take(5).Select(p => p.Person.Id).ToArray(), actual.TopPeople.Select(p => p.Person.Id).ToArray());
        foreach (var top in actual.TopTitles)
        {
            var expected = titles.Single(t => t.Item.Key == top.Item.Key);
            Assert.AreEqual(expected.RecordedPlays, top.RecordedPlays);
            CollectionAssert.AreEquivalent(expected.ViewerIds, top.ViewerIds);
            AssertWatch(expected.WatchTime, top.WatchTime);
        }
        foreach (var source in WatchTimeService.Sources(snapshot, selected, new(), fixture.Now, days))
        {
            var match = actual.Sources.Single(s => s.ConnectionId == source.ConnectionId);
            AssertWatch(source.WatchTime, match.WatchTime);
            CollectionAssert.AreEqual(source.EvidenceProviders, match.EvidenceProviders);
            var plays = currentEvents.Where(e => e.MediaServerConnectionId == source.ConnectionId).ToArray();
            Assert.AreEqual(plays.Count(e => e.ActiveSeconds >= new AppSettings().MinimumPlaySeconds) + plays.Count(e => e.Evidence == EvidenceKind.NativeHistory), match.RecordedPlays);
        }
        var duration = new SessionWatchTimeCalculator(snapshot);
        Assert.AreEqual(Math.Min(days ?? 30, 90), actual.Timeline.Length);
        foreach (var day in actual.Timeline)
        {
            var plays = currentEvents.Where(e => e.StartedAt.ToString("yyyy-MM-dd") == day.Date).ToArray();
            var time = duration.Calculate(plays);
            Assert.AreEqual(plays.Count(e => e.ActiveSeconds >= new AppSettings().MinimumPlaySeconds), day.Plays);
            Assert.AreEqual(plays.Count(e => e.Evidence == EvidenceKind.NativeHistory), day.Native);
            Assert.AreEqual(time.KnownHours ?? 0, day.Hours, 0.0000001);
            Assert.AreEqual(time.EstimatedHours ?? 0, day.EstimatedHours, 0.0000001);
            Assert.AreEqual(time.EstimatedPlays, day.EstimatedPlays);
        }
    }

    [TestMethod]
    public async Task EmptyOverviewAndViewerQueriesHaveBoundedEntitledDetails()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var empty = await fixture.Queries.DashboardAsync(null, null, false);
        Assert.AreEqual(0, empty.Movies);
        Assert.AreEqual(0, empty.Sessions);
        Assert.IsNull(empty.WatchTime.Hours);
        Assert.AreEqual(30, empty.Timeline.Length);
        Assert.IsTrue(empty.Timeline.All(day => day.Plays == 0 && day.Hours == 0));
        Assert.IsNull(empty.CleanupSummary);
        await SeedAsync(fixture, AnalyticsScalabilityFixture.Create(8, 12));
        var viewer = await fixture.Queries.DashboardAsync(30, "person-2", false);
        Assert.AreEqual(0, viewer.TopPeople.Length);
        Assert.AreEqual("person-2", viewer.Personal!.Person.Id);
        Assert.IsNull(viewer.CleanupSummary);
        Assert.AreEqual(0, viewer.UnmatchedAccounts);
        Assert.IsTrue(viewer.TopTitles.All(title => title.ViewerIds.Length == 0));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Queries.DashboardAsync(0, null, false));
    }

    [TestMethod]
    public async Task SharedPhysicalFilesAreCountedOnceAndDisabledConnectionsRefreshImmediately()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteManyAsync([fixture.Connection("plex"), fixture.Connection("jf", ProviderKind.Jellyfin)]);
        await fixture.SeedAsync(fixture.Movie("plex", "1", "1"), fixture.Movie("jf", "1", "1"));
        var shared = await fixture.Queries.DashboardAsync(null, null, true);
        Assert.AreEqual(1, shared.Movies);
        Assert.AreEqual(1000L, shared.EstimatedBytes);
        await fixture.SeedAsync(fixture.Movie("plex", "2", "2"), fixture.Movie("jf", "3", "3"));
        var dashboard = await fixture.Queries.DashboardAsync(null, null, true);
        Assert.AreEqual(3, dashboard.Movies);
        Assert.AreEqual(1000L, dashboard.EstimatedBytes);
        Assert.AreEqual(0, dashboard.CleanupSummary!.EligibleTitles, "A file shared by different titles is never eligible.");
        await fixture.Store.WriteAsync(fixture.Connection("plex") with { Enabled = false });
        var changed = await fixture.Queries.DashboardAsync(null, null, true);
        Assert.AreEqual(2, changed.Movies);
        CollectionAssert.AreEqual(new[] { "jf" }, changed.Sources.Select(source => source.ConnectionId).ToArray());
    }

    [TestMethod]
    public async Task AdministratorFilePreviewsAreBoundedWhileStorageTotalsIncludeAllFiles()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        var files = Enumerable.Range(0, 300).Select(i => new MediaFile($"/movies/edition-{i:D3}.mkv", 1000)).ToArray();
        await fixture.SeedAsync(fixture.Movie("plex") with { Files = [.. files] });

        var dashboard = await fixture.Queries.DashboardAsync(null, null, true);
        var preview = dashboard.TopTitles.Single().Item.Leaves.SelectMany(leaf => leaf.Files).ToArray();
        Assert.AreEqual(250, preview.Length);
        Assert.AreEqual(files[0], preview[0]);
        Assert.AreEqual(files[249], preview[249]);
        Assert.AreEqual(300000L, dashboard.EstimatedBytes);
    }

    [TestMethod]
    public async Task ThirtyThousandPlaybackRecordsDoNotBecomeDashboardObjects()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var seed = AnalyticsScalabilityFixture.Create(12, 24);
        await SeedAsync(fixture, seed);
        const int count = 30_000;
        await fixture.Store.WriteManyAsync(Enumerable.Range(0, count).Select(i => seed.Events[0] with
        {
            Id = "dashboard-scale-" + i,
            ExternalEventId = "dashboard-scale-" + i,
            StartedAt = fixture.Now.AddDays(-900 + i % 900),
            EndedAt = null
        }));
        await fixture.Queries.DashboardAsync(null, null, true);
        var before = GC.GetTotalAllocatedBytes(true);
        var watch = Stopwatch.StartNew();
        var dashboard = await fixture.Queries.DashboardAsync(null, null, true);
        watch.Stop();
        var allocated = GC.GetTotalAllocatedBytes(true) - before;

        Assert.AreEqual(count + seed.Events.Length, dashboard.Sessions);
        Assert.AreEqual(6, dashboard.TopTitles.Length);
        Assert.AreEqual(5, dashboard.TopPeople.Length);
        Assert.IsTrue(allocated < 8 * 1024 * 1024, $"Overview allocated {allocated:N0} managed bytes; history must remain in SQLite.");
        TestContext.WriteLine($"{dashboard.Sessions:N0} records; indexed overview: {watch.Elapsed.TotalMilliseconds:F1} ms, {allocated:N0} managed bytes.");
    }

    private static Task SeedAsync(TestFixture fixture, LibrarySnapshot seed) => fixture.Store.CommitAsync(seed.Connections.Select(ModelJson.Change)
        .Concat(seed.Sources.Select(ModelJson.Change)).Concat(seed.Identities.Select(ModelJson.Change)).Concat(seed.People.Select(ModelJson.Change))
        .Concat(seed.Users.Select(ModelJson.Change)).Concat(seed.Events.Select(ModelJson.Change)).Concat(seed.Counters.Select(ModelJson.Change))
        .Concat(seed.WatchTimes.Select(ModelJson.Change)));

    private static void AssertWatch(WatchTimeMetrics expected, WatchTimeMetrics actual)
    {
        Assert.AreEqual(expected.Hours ?? -1, actual.Hours ?? -1, 0.0000001);
        Assert.AreEqual(expected.KnownHours ?? -1, actual.KnownHours ?? -1, 0.0000001);
        Assert.AreEqual(expected.EstimatedHours ?? -1, actual.EstimatedHours ?? -1, 0.0000001);
        Assert.AreEqual(expected.EstimatedPlays, actual.EstimatedPlays);
        Assert.AreEqual(expected.ActivityEstimatedHours ?? -1, actual.ActivityEstimatedHours ?? -1, 0.0000001);
        Assert.AreEqual(expected.ActivityEstimatedPlays, actual.ActivityEstimatedPlays);
        Assert.AreEqual(expected.MissingDurationPlays, actual.MissingDurationPlays);
        Assert.AreEqual(expected.Source, actual.Source);
        Assert.AreEqual(expected.PlexAllTimeHours, actual.PlexAllTimeHours);
        Assert.AreEqual(expected.PlexAllTimeMovieHours, actual.PlexAllTimeMovieHours);
        Assert.AreEqual(expected.PlexAllTimeSeriesHours, actual.PlexAllTimeSeriesHours);
    }
}
