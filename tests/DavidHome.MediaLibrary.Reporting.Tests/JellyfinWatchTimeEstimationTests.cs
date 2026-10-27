using System.Security.Claims;
using System.Text.Json;
using DavidHome.MediaLibrary.Reporting.Api;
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

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void CountersNeverAssumeFullViewingEvenWhenEstimatesAreEnabled(bool enabled)
    {
        var snapshot = Snapshot(enabled);
        Assert.IsNull(Time(snapshot).Hours);
        Assert.AreEqual(0, Time(snapshot).EstimatedPlays);
        Assert.IsTrue(new AnalyticsService().Titles(snapshot, new(), Now).All(title => title.WatchHours is null));
        Assert.AreEqual(7, new AnalyticsService().Titles(snapshot, new(), Now).Sum(title => title.ProviderPlayCount));
        Assert.AreEqual(0, snapshot.Events.Length);
    }

    [TestMethod]
    public void PartialActivityIsOptInAndNeverBecomesMeasuredTimeOrACompletedViewing()
    {
        var snapshot = Snapshot() with
        {
            Events = [Activity("movie", 300)]
        };
        Assert.IsNull(Time(snapshot).Hours);
        Assert.AreEqual(1, Time(snapshot).MissingDurationPlays);
        snapshot = snapshot with
        {
            Connections = [snapshot.Connections[0] with { EstimateWatchTime = true }]
        };
        var time = Time(snapshot);
        Assert.AreEqual(300d / 3600, time.Hours);
        Assert.AreEqual(time.Hours, time.ActivityEstimatedHours);
        Assert.AreEqual(1, time.ActivityEstimatedPlays);
        Assert.IsNull(time.KnownHours);
        StringAssert.Contains(time.Source, "elapsed time; includes pauses");
        var titles = new AnalyticsService().Titles(snapshot, new(), Now);
        Assert.AreEqual(1, titles.Sum(title => title.RecordedPlays));
        Assert.AreEqual(0, titles.Sum(title => title.Plays));
        Assert.AreEqual(0, titles.Sum(title => title.Completions));
        Assert.IsNull(snapshot.Events[0].ActiveSeconds);
        Assert.IsNull(snapshot.Events[0].ProgressPercent);
        Assert.AreEqual(time.Hours, new AnalyticsService().People(snapshot, new(), Now).Single().WatchHours);
    }

    [DataTestMethod]
    [DataRow(0d, EvidenceKind.DetailedSession)]
    [DataRow(60d, EvidenceKind.DetailedSession)]
    [DataRow(1800d, EvidenceKind.DetailedSession)]
    [DataRow(0d, EvidenceKind.ObservedSession)]
    [DataRow(60d, EvidenceKind.ObservedSession)]
    [DataRow(1800d, EvidenceKind.ObservedSession)]
    public void MeasuredDurationsIncludingZeroReplaceTheMatchingEstimate(double seconds, EvidenceKind evidence)
    {
        var activity = Activity("movie", 3600);
        var measured = activity with
        {
            Id = "measured",
            ExternalEventId = "measured",
            Evidence = evidence,
            ActivityEstimatedSeconds = null,
            ActiveSeconds = seconds
        };
        var snapshot = Snapshot(true) with
        {
            Events = [activity, measured, measured with { Id = "reimported" }]
        };
        Assert.AreEqual(seconds / 3600, Time(snapshot).Hours);
        Assert.AreEqual(seconds / 3600, Time(snapshot).KnownHours);
        Assert.AreEqual(0, Time(snapshot).EstimatedPlays);
        Assert.AreEqual(1, AnalyticsService.SelectEvents(snapshot).Length);
    }

    [TestMethod]
    public void PluginRetentionDoesNotEraseOlderActivityOrUnmatchedLiveSamples()
    {
        var activity = Activity("movie", 300) with
        {
            StartedAt = Now.AddYears(-1),
            EndedAt = Now.AddYears(-1).AddMinutes(5)
        };
        var observed = Activity("movie", 0) with
        {
            Id = "sample",
            ExternalEventId = "sample",
            StartedAt = Now.AddDays(-2),
            EndedAt = Now.AddDays(-2).AddMinutes(30),
            Evidence = EvidenceKind.ObservedSession,
            ActiveSeconds = 1800
        };
        var snapshot = Snapshot(true) with
        {
            Connections = [Snapshot(true).Connections[0] with { DetailedHistoryFrom = Now.AddYears(-10) }],
            Events = [activity, observed]
        };
        Assert.AreEqual(2, AnalyticsService.SelectEvents(snapshot).Length);
        Assert.AreEqual(0.5 + 300d / 3600, Time(snapshot).Hours);
        Assert.AreEqual(1, Time(snapshot).ActivityEstimatedPlays);
    }

    [TestMethod]
    public void ActualPlaybackDatesApplyToEveryReportingPeriod()
    {
        var older = Activity("episode", 900) with
        {
            StartedAt = Now.AddDays(-400),
            EndedAt = Now.AddDays(-400).AddMinutes(15)
        };
        var snapshot = Snapshot(true) with
        {
            Events = [Activity("movie", 1800), older]
        };
        Assert.AreEqual(0.75d, Time(snapshot).Hours);
        foreach (var days in new[] { 30, 365 })
        {
            Assert.AreEqual(0.5d, Time(snapshot, days).Hours);
            Assert.AreEqual(1, Time(snapshot, days).ActivityEstimatedPlays);
            Assert.AreEqual(0.5d, new AnalyticsService().People(snapshot, new(), Now, days).Single().WatchHours);
            Assert.AreEqual(0.5d, new AnalyticsService().Titles(snapshot, new(), Now, days).Sum(title => title.WatchHours));
        }
    }

    [TestMethod]
    public void MissingActivityAndMissingPluginDurationsStayUnknownRegardlessOfRuntime()
    {
        var snapshot = Snapshot(true) with
        {
            Events = [Activity("movie", null), Activity("episode", null) with
        { Evidence = EvidenceKind.DetailedSession, RuntimeSeconds = 1800 }]
        };
        Assert.IsNull(Time(snapshot).Hours);
        Assert.AreEqual(0, Time(snapshot).EstimatedPlays);
        Assert.AreEqual(2, Time(snapshot).MissingDurationPlays);
    }

    [TestMethod]
    public void DuplicateRowsAreOneIntervalAndActualReplaysRemainSeparate()
    {
        var play = Activity("movie", 300);
        var replay = play with
        {
            Id = "replay",
            ExternalEventId = "replay",
            StartedAt = Now.AddDays(-2),
            EndedAt = Now.AddDays(-2).AddMinutes(5)
        };
        var snapshot = Snapshot(true) with
        {
            Events = [play, play with { Id = "duplicate" }, replay]
        };
        Assert.AreEqual(600d / 3600, Time(snapshot).Hours);
        Assert.AreEqual(2, Time(snapshot).ActivityEstimatedPlays);
    }

    [TestMethod]
    public void LinkedAccountsRemainIndependentWhenMatchingActivityToPluginRecords()
    {
        var activity = Activity("movie", 300);
        var snapshot = Snapshot(true) with
        {
            Users = [.. Snapshot().Users, new() { Id = "second-account", ConnectionId = "jf", ExternalId = "second", PersonId = "person" }],
            People = [.. Snapshot().People, new() { Id = "other", Name = "Another person" }],
            Events = [activity, activity with { Id = "measured", ExternalEventId = "measured", ExternalUserId = "second",
                ActiveSeconds = 600, Evidence = EvidenceKind.DetailedSession }]
        };
        Assert.AreEqual(900d / 3600, Time(snapshot, personId: "person").Hours);
        Assert.AreEqual(1, Time(snapshot).ActivityEstimatedPlays);
        Assert.IsNull(Time(snapshot, personId: "other").Hours);
    }

    [TestMethod]
    public void LibraryAndEnabledConnectionFiltersApplyBeforeEstimating()
    {
        var snapshot = Snapshot(true) with
        {
            Events = [Activity("movie", 1800), Activity("episode", 900)]
        };
        foreach (var connection in new[]
        {
            snapshot.Connections[0] with { Enabled = false },
            snapshot.Connections[0] with { EstimateWatchTime = false },
            snapshot.Connections[0] with { LibraryIds = ["another-library"] }
        })
        {
            Assert.IsNull(Time(snapshot with
            {
                Connections = [connection]
            }).Hours);
        }

        Assert.AreEqual(0.5d, Time(snapshot with
        {
            Connections = [snapshot.Connections[0] with { LibraryIds = ["movies"] }]
        }).Hours);
        Assert.AreEqual(0.25d, Time(snapshot with
        {
            Connections = [snapshot.Connections[0] with { LibraryIds = ["tv"] }]
        }).Hours);
        Assert.IsNull(Time(snapshot with
        {
            Sources = []
        }).Hours);
    }

    [TestMethod]
    public void IndependentServersDoNotReplaceEachOthersActivityAndPlexTotalsStaySeparate()
    {
        var snapshot = Snapshot(true);
        snapshot = snapshot with
        {
            Connections = [.. snapshot.Connections, snapshot.Connections[0] with { Id = "other-jf" }, new() { Id = "plex", Kind = ProviderKind.Plex, ServerIdentity = "pms" }],
            Sources = [.. snapshot.Sources, snapshot.Sources[0] with { Id = Identity.For("other-jf", "movie"), ConnectionId = "other-jf" }],
            Users = [.. snapshot.Users, new() { Id = "other-jf-user", ConnectionId = "other-jf", ExternalId = "user", PersonId = "person" },
                new() { Id = "plex-user", ConnectionId = "plex", ExternalId = "user", PersonId = "person" }],
            Events = [Activity("movie", 1800), Activity("movie", 900) with { ConnectionId = "other-jf", MediaServerConnectionId = "other-jf" }],
            WatchTimes = [new() { Id = "plex-total", ConnectionId = "plex", ServerIdentity = "pms", ObservedAt = Now,
                Users = [new() { ExternalUserId = "user", MovieSeconds = 10800 }] }]
        };
        var time = Time(snapshot, personId: "person");
        Assert.AreEqual(3.75d, time.Hours);
        Assert.AreEqual(3d, time.KnownHours);
        Assert.AreEqual(0.75d, time.ActivityEstimatedHours);
        Assert.AreEqual(2, time.ActivityEstimatedPlays);
        Assert.AreEqual(3d, time.PlexAllTimeHours);
    }

    [TestMethod]
    public async Task ActivityEstimatesReachDashboardTimelineTitlesPeopleAndCleanup()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var connection = fixture.Connection("jf", ProviderKind.Jellyfin) with
        {
            EstimateWatchTime = true
        };
        await fixture.Store.WriteAsync(connection);
        await fixture.SeedAsync(fixture.Movie("jf") with
        {
            RuntimeSeconds = 7200
        });
        await fixture.Store.WriteAsync(new Person { Id = "person", Name = "Viewer" });
        await fixture.Store.WriteAsync(new ExternalUser { Id = "user", ConnectionId = "jf", ExternalId = "user", PersonId = "person" });
        var started = DateTimeOffset.UtcNow.AddHours(-1);
        await fixture.Store.WriteAsync(Activity("1", 300) with
        {
            StartedAt = started,
            EndedAt = started.AddMinutes(5)
        });
        var context = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, "admin")], "test")) }
        };
        var accounts = new AccountService(fixture.Store, new PasswordHasher<LocalAccount>(), fixture.AccountGate);
        var dashboard = new DashboardController(fixture.Store, accounts, fixture.Catalog, fixture.Analytics, fixture.Cleanup) { ControllerContext = context };
        var library = new LibraryController(fixture.Queries) { ControllerContext = context };
        foreach (var days in new int?[] { null, 30, 365 })
        {
            var response = Json((OkObjectResult)await dashboard.DashboardAsync(days, default));
            Assert.AreEqual(1, response.GetProperty("watchTime").GetProperty("activityEstimatedPlays").GetInt32());
            Assert.AreEqual(300d / 3600, response.GetProperty("watchHours").GetDouble());
            Assert.AreEqual(300d / 3600, response.GetProperty("topPeople")[0].GetProperty("watchHours").GetDouble());
            Assert.AreEqual(300d / 3600, response.GetProperty("timeline").EnumerateArray().Sum(day => day.GetProperty("estimatedHours").GetDouble()));
            Assert.AreEqual(1, response.GetProperty("recordedPlays").GetInt32());
            Assert.AreEqual(0, response.GetProperty("plays").GetInt32());
            var titles = Json((OkObjectResult)await library.LibraryAsync(new()
            {
                Days = days
            }));
            Assert.AreEqual(1, titles.GetProperty("items")[0].GetProperty("watchTime").GetProperty("activityEstimatedPlays").GetInt32());
        }
        var snapshot = await fixture.Catalog.ReadAsync();
        var watchers = Json((OkObjectResult)await library.WatchersAsync(snapshot.Titles.Single().Key, new(), default));
        Assert.AreEqual(300d / 3600, watchers.GetProperty("items")[0].GetProperty("watchHours").GetDouble());
        var off = snapshot with
        {
            Connections = [connection with { EstimateWatchTime = false }]
        };
        var policy = new CleanupPolicy { MaximumPlays = 3 };
        var before = fixture.Cleanup.Evaluate(off, new(), policy, [], fixture.Now).Single();
        var after = fixture.Cleanup.Evaluate(snapshot, new(), policy, [], fixture.Now).Single();
        Assert.AreEqual(before.Eligible, after.Eligible);
        CollectionAssert.AreEqual(before.Reasons, after.Reasons);
        Assert.AreEqual(300d / 3600, after.Metrics.WatchHours);
        Assert.AreEqual(1, after.Metrics.WatchTime.ActivityEstimatedPlays);
    }

    [DataTestMethod]
    [DataRow("same", 1, 1)]
    [DataRow("libraries", 0, 0)]
    [DataRow("lookback", 0, 0)]
    [DataRow("plugin", 1, 0)]
    public async Task ChangedImportScopeBackfillsWithoutMakingTheEstimateToggleRequireAReimport(string change, int activityVersion, int pluginVersion)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("jf", ProviderKind.Jellyfin) with
        {
            Enabled = false,
            ImportPlaybackReporting = false,
            ActivityHistoryVersion = 1,
            PlaybackHistoryVersion = 1
        });
        var controller = new ConnectionsController(fixture.Gate, fixture.Store, new(false), fixture.Cleanup, fixture.Sync, new PlainSecrets(), fixture.PlexSetup)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        await controller.SaveConnectionAsync("jf", new ConnectionInput(ProviderKind.Jellyfin, null, "http://local.test", null,
            false, null, change == "libraries" ? ["movies"] : [], [], null, false, false, false,
            ImportPlaybackReporting: change == "plugin", HistoryImportDays: change == "lookback" ? 4000 : 3650,
            EstimateWatchTime: true), default);
        var saved = await fixture.Store.ReadAsync<Connection>("jf");
        Assert.AreEqual(activityVersion, saved!.ActivityHistoryVersion);
        Assert.AreEqual(pluginVersion, saved.PlaybackHistoryVersion);
        Assert.IsTrue(saved.EstimateWatchTime);
    }

    private static JsonElement Json(OkObjectResult result) => JsonSerializer.SerializeToElement(result.Value, ModelJson.Options);

    private static WatchTimeMetrics Time(LibrarySnapshot snapshot, int? days = null, string? personId = null) =>
        WatchTimeService.Calculate(snapshot, AnalyticsService.SelectEvents(snapshot), Now, days, personId);

    private static PlayEvent Activity(string item, double? seconds) => new()
    {
        Id = item + "-activity",
        ConnectionId = "jf",
        MediaServerConnectionId = "jf",
        ExternalItemId = item,
        ExternalUserId = "user",
        ExternalEventId = item + "-activity",
        StartedAt = Now.AddDays(-1),
        EndedAt = seconds.HasValue ? Now.AddDays(-1).AddSeconds(seconds.Value) : null,
        ActivityEstimatedSeconds = seconds,
        Evidence = EvidenceKind.NativeHistory
    };

    private static LibrarySnapshot Snapshot(bool estimate = false)
    {
        var movie = new SourceItem { Id = Identity.For("jf", "movie"), ConnectionId = "jf", ExternalId = "movie", Kind = MediaKind.Movie, LibraryId = "movies", RuntimeSeconds = 7200 };
        var series = new SourceItem { Id = Identity.For("jf", "series"), ConnectionId = "jf", ExternalId = "series", Kind = MediaKind.Series, LibraryId = "tv", RuntimeSeconds = 999999 };
        var episode = new SourceItem { Id = Identity.For("jf", "episode"), ConnectionId = "jf", ExternalId = "episode", Kind = MediaKind.Episode, SeriesExternalId = "series", LibraryId = "tv", RuntimeSeconds = 1800 };
        return new LibrarySnapshot([new() { Id = "jf", Kind = ProviderKind.Jellyfin, EstimateWatchTime = estimate, LastSuccessfulSync = Now }],
            [movie, series, episode], [new() { Key = "film", Kind = MediaKind.Movie, Sources = [movie], Leaves = [movie] }, new() { Key = "show", Kind = MediaKind.Series, Sources = [series], Leaves = [episode] }],
            [new() { Id = "user", ConnectionId = "jf", ExternalId = "user", PersonId = "person" }], [new() { Id = "person", Name = "Viewer" }], [],
            [new() { Id = "movie-counter", ConnectionId = "jf", ExternalItemId = "movie", ExternalUserId = "user", PlayCount = 3 },
                new() { Id = "episode-counter", ConnectionId = "jf", ExternalItemId = "episode", ExternalUserId = "user", PlayCount = 4 }],
            [], [], [new() { Id = "film", SourceItemIds = [movie.Id] }, new() { Id = "show", SourceItemIds = [series.Id] }]);
    }
}
