using System.Security.Claims;
using System.Text.Json;
using DavidHome.MediaLibrary.Reporting.Controllers;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;
using DavidHome.MediaLibrary.Reporting.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class JellyfinWatchTimeEstimationTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 20, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void CountersWithoutAPluginAreOptInAndNeverCreatePlaybackEvidence()
    {
        var snapshot = Snapshot();
        Assert.IsNull(Time(snapshot).Hours);
        Assert.AreEqual(0, Time(snapshot).EstimatedPlays);

        snapshot = snapshot with { Connections = [snapshot.Connections[0] with { EstimateWatchTime = true }] };
        var time = Time(snapshot);
        Assert.AreEqual(8d, time.Hours);
        Assert.AreEqual(8d, time.EstimatedHours);
        Assert.AreEqual(8d, time.CounterEstimatedHours);
        Assert.AreEqual(7, time.EstimatedPlays);
        Assert.AreEqual(7, time.CounterEstimatedPlays);
        Assert.IsNull(time.KnownHours);
        StringAssert.Contains(time.Source, "Jellyfin counter estimates (all time");
        Assert.AreEqual(0, snapshot.Events.Length);
        var titles = new AnalyticsService().Titles(snapshot, new(), Now);
        Assert.AreEqual(6d, titles.Single(title => title.Item.Kind == MediaKind.Movie).WatchHours);
        Assert.AreEqual(2d, titles.Single(title => title.Item.Kind == MediaKind.Series).WatchHours, "Use the exact episode runtime, never the series runtime.");
        Assert.AreEqual(0, titles.Sum(title => title.RecordedPlays));
        Assert.AreEqual(0, titles.Sum(title => title.Plays));
        Assert.AreEqual(0, titles.Sum(title => title.Completions));
        Assert.AreEqual(7, titles.Sum(title => title.ProviderPlayCount));
        Assert.AreEqual(8d, new AnalyticsService().People(snapshot, new(), Now).Single().WatchHours);
    }

    [DataTestMethod]
    [DataRow(0d)]
    [DataRow(60d)]
    [DataRow(1800d)]
    public void MeasuredSessionsIncludingZeroAndUnqualifiedPlaysReplaceCounterEstimates(double activeSeconds)
    {
        var play = Play("movie", activeSeconds);
        var snapshot = Snapshot(true) with { Events = [play, play with { Id = "reimported-row" }] };
        var time = Time(snapshot);
        Assert.AreEqual(6d + activeSeconds / 3600, time.Hours!.Value, 0.0000001);
        Assert.AreEqual(activeSeconds / 3600, time.KnownHours);
        Assert.AreEqual(6d, time.CounterEstimatedHours);
        Assert.AreEqual(6, time.CounterEstimatedPlays);
        var titles = new AnalyticsService().Titles(snapshot, new(), Now);
        Assert.AreEqual(activeSeconds >= 120 ? 1 : 0, titles.Sum(title => title.Plays));
        Assert.AreEqual(1, AnalyticsService.SelectEvents(snapshot).Length, "Repeated imports are one represented session.");
    }

    [TestMethod]
    public void OnlyDatedRecordsContributeToRollingPeriods()
    {
        var snapshot = Snapshot(true) with
        {
            Events = [Play("movie", 1800), Play("episode", 900) with { StartedAt = Now.AddDays(-400) }]
        };
        var all = Time(snapshot);
        Assert.AreEqual(6.25d, all.Hours);
        Assert.AreEqual(0.75d, all.KnownHours);
        Assert.AreEqual(5.5d, all.CounterEstimatedHours);
        foreach (var days in new[] { 30, 365 })
        {
            var time = Time(snapshot, days);
            Assert.AreEqual(0.5d, time.Hours);
            Assert.AreEqual(0.5d, time.KnownHours);
            Assert.IsNull(time.EstimatedHours);
            Assert.IsNull(time.CounterEstimatedHours);
            Assert.AreEqual(0, time.EstimatedPlays);
            Assert.AreEqual(0.5d, new AnalyticsService().People(snapshot, new(), Now, days).Single().WatchHours);
            Assert.AreEqual(0.5d, new AnalyticsService().Titles(snapshot, new(), Now, days).Sum(title => title.WatchHours));
        }
    }

    [TestMethod]
    public void ASessionWithoutDurationIsEstimatedOnceAndKeepsItsRealDate()
    {
        var snapshot = Snapshot(true) with { Events = [Play("movie", null)] };
        var all = Time(snapshot);
        Assert.AreEqual(8d, all.Hours);
        Assert.AreEqual(8d, all.EstimatedHours);
        Assert.AreEqual(6d, all.CounterEstimatedHours);
        Assert.AreEqual(7, all.EstimatedPlays);
        Assert.AreEqual(6, all.CounterEstimatedPlays);
        var recent = Time(snapshot, 30);
        Assert.AreEqual(2d, recent.Hours);
        Assert.AreEqual(1, recent.EstimatedPlays);
        Assert.AreEqual(0, recent.CounterEstimatedPlays);
        Assert.AreEqual(0, new AnalyticsService().Titles(snapshot, new(), Now).Sum(title => title.RecordedPlays));
    }

    [TestMethod]
    public void ANewSessionAfterTheCounterSnapshotDoesNotRemoveAnEarlierHistoricalEstimate()
    {
        var snapshot = Snapshot(true) with { Events = [Play("movie", 3600) with { StartedAt = Now.AddHours(1) }] };
        Assert.AreEqual(9d, Time(snapshot).Hours);
        Assert.AreEqual(8d, Time(snapshot).CounterEstimatedHours);
        snapshot = snapshot with { Counters = snapshot.Counters.Select(counter => counter with { ObservedAt = Now.AddHours(2) }).ToArray() };
        Assert.AreEqual(7d, Time(snapshot).Hours, "A refreshed counter now includes the represented session.");
        snapshot = snapshot with { Counters = snapshot.Counters.Select(counter => counter with { ObservedAt = default }).ToArray() };
        Assert.AreEqual(7d, Time(snapshot).Hours, "Legacy counter snapshots without a timestamp still exclude known sessions.");
    }

    [DataTestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(5)]
    public void TheNewestCounterSnapshotWinsIncludingAResetToZero(int count)
    {
        var snapshot = Snapshot(true);
        var movie = snapshot.Counters[0];
        snapshot = snapshot with
        {
            Counters = [.. snapshot.Counters, movie with { Id = "new-snapshot", PlayCount = count, ObservedAt = Now.AddHours(1) }]
        };
        var time = Time(snapshot);
        Assert.AreEqual(2d + count * 2, time.Hours);
        Assert.AreEqual(4 + count, time.CounterEstimatedPlays);
    }

    [TestMethod]
    public void AlternateVersionsSharingUserDataAreOneCounterAndEitherVersionCanHaveSessionEvidence()
    {
        var snapshot = Snapshot(true);
        var movie = snapshot.Sources[0];
        var alternate = movie with { Id = Identity.For("jf", "alternate"), ExternalId = "alternate" };
        snapshot = snapshot with
        {
            Sources = [.. snapshot.Sources, alternate],
            Counters = [.. snapshot.Counters, snapshot.Counters[0] with { Id = "alternate-counter", ExternalItemId = "alternate", ObservedAt = Now.AddMinutes(1) }],
            Events = [Play("movie", 1800)]
        };
        var time = Time(snapshot);
        Assert.AreEqual(6.5d, time.Hours);
        Assert.AreEqual(6d, time.CounterEstimatedHours);
        Assert.AreEqual(6, time.CounterEstimatedPlays);
        snapshot = snapshot with
        {
            Titles = [.. snapshot.Titles, new() { Key = "unreconciled-copy", Kind = MediaKind.Movie, Sources = [alternate], Leaves = [alternate] }],
            Identities = [.. snapshot.Identities, new() { Id = "unreconciled-copy", SourceItemIds = [alternate.Id] }]
        };
        Assert.AreEqual(6.5d, new AnalyticsService().Titles(snapshot, new(), Now).Sum(title => title.WatchHours),
            "A shared counter must be attributed only once even before alternate versions are reconciled into one logical title.");
    }

    [TestMethod]
    public void LegacyCountersWithoutASharedProviderKeyStillExcludeTheExactItemsSessions()
    {
        var snapshot = Snapshot(true);
        snapshot = snapshot with
        {
            Counters = snapshot.Counters.Select(counter => counter with { ProviderItemKey = null }).ToArray(),
            Events = [Play("movie", 1800)]
        };
        Assert.AreEqual(6.5d, Time(snapshot).Hours);
        Assert.AreEqual(6, Time(snapshot).CounterEstimatedPlays);
    }

    [TestMethod]
    public void LinkedAccountsKeepIndependentCountersAndPersonScoping()
    {
        var snapshot = Snapshot(true);
        snapshot = snapshot with
        {
            Users = [.. snapshot.Users, new() { Id = "second-account", ConnectionId = "jf", ExternalId = "second", PersonId = "person" }],
            People = [.. snapshot.People, new() { Id = "other", Name = "Another person" }],
            Counters = [.. snapshot.Counters, snapshot.Counters[0] with { Id = "second-counter", ExternalUserId = "second", PlayCount = 2 }],
            Events = [Play("movie", 1800)]
        };
        Assert.AreEqual(10.5d, Time(snapshot, personId: "person").Hours);
        Assert.AreEqual(8, Time(snapshot, personId: "person").CounterEstimatedPlays);
        Assert.IsNull(Time(snapshot, personId: "other").Hours);
        Assert.AreEqual(10.5d, new AnalyticsService().People(snapshot, new(), Now).Single(person => person.Person.Id == "person").WatchHours);
        Assert.AreEqual(10.5d, new AnalyticsService().Titles(snapshot, new(), Now, personId: "person").Sum(title => title.WatchHours));
    }

    [TestMethod]
    public void EnabledProviderLibraryAndSourceFiltersApplyBeforeEstimating()
    {
        var snapshot = Snapshot(true);
        foreach (var connection in new[]
        {
            snapshot.Connections[0] with { Enabled = false },
            snapshot.Connections[0] with { EstimateWatchTime = false },
            snapshot.Connections[0] with { Kind = ProviderKind.Plex },
            snapshot.Connections[0] with { LibraryIds = ["another-library"] }
        })
        {
            Assert.IsNull(Time(snapshot with { Connections = [connection] }).Hours);
        }
        Assert.AreEqual(6d, Time(snapshot with { Connections = [snapshot.Connections[0] with { LibraryIds = ["movies"] }] }).Hours);
        Assert.AreEqual(2d, Time(snapshot with { Connections = [snapshot.Connections[0] with { LibraryIds = ["tv"] }] }).Hours);
        Assert.IsNull(Time(snapshot with { Sources = [] }).Hours);
        Assert.IsNull(Time(snapshot with { Counters = [snapshot.Counters[0] with { ExternalItemId = "series", PlayCount = 100 }] }).Hours,
            "A series-level counter and runtime must never substitute for episode runtimes.");
    }

    [DataTestMethod]
    [DataRow(null)]
    [DataRow(0d)]
    [DataRow(-1d)]
    [DataRow(double.NaN)]
    [DataRow(double.PositiveInfinity)]
    public void UnknownOrInvalidExactRuntimesRemainUnknown(double? runtime)
    {
        var snapshot = Snapshot(true);
        snapshot = snapshot with { Sources = snapshot.Sources.Select(source => source.ExternalId == "movie" ? source with { RuntimeSeconds = runtime } : source).ToArray() };
        var time = Time(snapshot);
        Assert.AreEqual(2d, time.Hours);
        Assert.AreEqual(4, time.CounterEstimatedPlays);
        Assert.AreEqual(3, time.MissingDurationPlays);
        Assert.IsNull(time.KnownHours);
    }

    [TestMethod]
    public void IndependentServersAndTheirIdenticalUserDataKeysDoNotCollide()
    {
        var snapshot = Snapshot(true);
        snapshot = snapshot with
        {
            Connections = [.. snapshot.Connections, snapshot.Connections[0] with { Id = "other-jf" }, new() { Id = "plex", Kind = ProviderKind.Plex, ServerIdentity = "pms" }],
            Sources = [.. snapshot.Sources, snapshot.Sources[0] with { Id = Identity.For("other-jf", "movie"), ConnectionId = "other-jf", RuntimeSeconds = 3600 }],
            Users = [.. snapshot.Users, new() { Id = "other-jf-user", ConnectionId = "other-jf", ExternalId = "user", PersonId = "person" },
                new() { Id = "plex-user", ConnectionId = "plex", ExternalId = "user", PersonId = "person" }],
            Counters = [.. snapshot.Counters, snapshot.Counters[0] with { Id = "other-jf-counter", ConnectionId = "other-jf", PlayCount = 2 }],
            WatchTimes = [new() { Id = "plex-total", ConnectionId = "plex", ServerIdentity = "pms", ObservedAt = Now,
                Users = [new() { ExternalUserId = "user", MovieSeconds = 10800 }] }]
        };
        var time = Time(snapshot, personId: "person");
        Assert.AreEqual(13d, time.Hours);
        Assert.AreEqual(3d, time.KnownHours);
        Assert.AreEqual(10d, time.CounterEstimatedHours);
        Assert.AreEqual(9, time.CounterEstimatedPlays);
        Assert.AreEqual(3d, time.PlexAllTimeHours);
        StringAssert.Contains(time.Source, "Plex server totals");
        StringAssert.Contains(time.Source, "Jellyfin counter estimates");
    }

    [TestMethod]
    public async Task EstimatesReachDashboardLibraryPeopleAndCleanupWithoutInventingDatedActivity()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var connection = fixture.Connection("jf", ProviderKind.Jellyfin) with { EstimateWatchTime = true };
        await fixture.Store.WriteAsync(connection);
        await fixture.SeedAsync(fixture.Movie("jf") with { RuntimeSeconds = 7200 });
        await fixture.Store.WriteAsync(new Person { Id = "person", Name = "Viewer" });
        await fixture.Store.WriteAsync(new ExternalUser { Id = "user", ConnectionId = "jf", ExternalId = "user", PersonId = "person" });
        await fixture.Store.WriteAsync(new UsageCounter
        {
            Id = "counter",
            ConnectionId = "jf",
            ExternalItemId = "1",
            ExternalUserId = "user",
            PlayCount = 3,
            ObservedAt = fixture.Now,
            LastPlayedAt = fixture.Now.AddDays(-400)
        });
        var context = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, "admin")], "test")) }
        };
        var accounts = new AccountService(fixture.Store, new PasswordHasher<LocalAccount>(), fixture.Gate);
        var dashboard = new DashboardController(fixture.Store, accounts, fixture.Catalog, fixture.Analytics) { ControllerContext = context };
        var library = new LibraryController(fixture.Store, fixture.Catalog, fixture.Analytics) { ControllerContext = context };
        foreach (var days in new int?[] { null, 30, 365 })
        {
            var response = Json((OkObjectResult)await dashboard.DashboardAsync(days, default));
            var time = response.GetProperty("watchTime");
            Assert.AreEqual(days is null ? 3 : 0, time.GetProperty("counterEstimatedPlays").GetInt32());
            if (days is null)
            {
                Assert.AreEqual(6d, response.GetProperty("watchHours").GetDouble());
                Assert.AreEqual(6d, response.GetProperty("topPeople")[0].GetProperty("watchHours").GetDouble());
            }
            else
            {
                Assert.AreEqual(JsonValueKind.Null, response.GetProperty("watchHours").ValueKind);
            }
            Assert.IsTrue(response.GetProperty("timeline").EnumerateArray().All(day => day.GetProperty("estimatedPlays").GetInt32() == 0 && day.GetProperty("hours").GetDouble() == 0));
            Assert.AreEqual(0, response.GetProperty("recordedPlays").GetInt32());
            var titles = Json((OkObjectResult)await library.LibraryAsync(null, null, null, days));
            Assert.AreEqual(days is null ? 3 : 0, titles.GetProperty("items")[0].GetProperty("watchTime").GetProperty("counterEstimatedPlays").GetInt32());
        }
        var snapshot = await fixture.Catalog.ReadAsync();
        var watchers = Json((OkObjectResult)await library.WatchersAsync(snapshot.Titles.Single().Key, null, default));
        Assert.AreEqual(6d, watchers[0].GetProperty("watchHours").GetDouble());
        Assert.AreEqual(3, watchers[0].GetProperty("watchTime").GetProperty("counterEstimatedPlays").GetInt32());
        var off = snapshot with { Connections = [connection with { EstimateWatchTime = false }] };
        foreach (var maximum in new[] { 0, 3 })
        {
            var policy = new CleanupPolicy { MaximumPlays = maximum };
            var before = fixture.Cleanup.Evaluate(off, new(), policy, [], fixture.Now).Single();
            var after = fixture.Cleanup.Evaluate(snapshot, new(), policy, [], fixture.Now).Single();
            Assert.AreEqual(maximum == 3, after.Eligible);
            Assert.AreEqual(before.Eligible, after.Eligible);
            CollectionAssert.AreEqual(before.Reasons, after.Reasons);
            Assert.AreEqual(6d, after.Metrics.WatchHours);
            Assert.AreEqual(3, after.Metrics.WatchTime.CounterEstimatedPlays);
        }
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<PlayEvent>()).Length);
    }

    private static JsonElement Json(OkObjectResult result) => JsonSerializer.SerializeToElement(result.Value, ModelJson.Options);

    private static WatchTimeMetrics Time(LibrarySnapshot snapshot, int? days = null, string? personId = null) =>
        WatchTimeService.Calculate(snapshot, AnalyticsService.SelectEvents(snapshot), Now, days, personId);

    private static PlayEvent Play(string item, double? seconds) => new()
    {
        Id = item + "-session",
        ConnectionId = "jf",
        MediaServerConnectionId = "jf",
        ExternalItemId = item,
        ExternalUserId = "user",
        ExternalEventId = item + "-session",
        StartedAt = Now.AddDays(-1),
        ActiveSeconds = seconds,
        Evidence = EvidenceKind.DetailedSession
    };

    private static LibrarySnapshot Snapshot(bool estimate = false)
    {
        var movie = new SourceItem { Id = Identity.For("jf", "movie"), ConnectionId = "jf", ExternalId = "movie", Kind = MediaKind.Movie, LibraryId = "movies", RuntimeSeconds = 7200 };
        var series = new SourceItem { Id = Identity.For("jf", "series"), ConnectionId = "jf", ExternalId = "series", Kind = MediaKind.Series, LibraryId = "tv", RuntimeSeconds = 999999 };
        var episode = new SourceItem { Id = Identity.For("jf", "episode"), ConnectionId = "jf", ExternalId = "episode", Kind = MediaKind.Episode, SeriesExternalId = "series", LibraryId = "tv", RuntimeSeconds = 1800 };
        return new LibrarySnapshot([new() { Id = "jf", Kind = ProviderKind.Jellyfin, EstimateWatchTime = estimate, LastSuccessfulSync = Now }],
            [movie, series, episode], [new() { Key = "film", Kind = MediaKind.Movie, Sources = [movie], Leaves = [movie] }, new() { Key = "show", Kind = MediaKind.Series, Sources = [series], Leaves = [episode] }],
            [new() { Id = "user", ConnectionId = "jf", ExternalId = "user", PersonId = "person" }], [new() { Id = "person", Name = "Viewer" }], [],
            [new() { Id = "movie-counter", ConnectionId = "jf", ExternalItemId = "movie", ProviderItemKey = "movie-key", ExternalUserId = "user", PlayCount = 3, ObservedAt = Now },
                new() { Id = "episode-counter", ConnectionId = "jf", ExternalItemId = "episode", ProviderItemKey = "episode-key", ExternalUserId = "user", PlayCount = 4, ObservedAt = Now }],
            [], [], [new() { Id = "film", SourceItemIds = [movie.Id] }, new() { Id = "show", SourceItemIds = [series.Id] }]);
    }
}
