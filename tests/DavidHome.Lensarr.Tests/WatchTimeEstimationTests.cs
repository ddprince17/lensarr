using System.Security.Claims;
using System.Text.Json;
using DavidHome.Lensarr.Api;
using DavidHome.Lensarr.Controllers;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class WatchTimeEstimationTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 20, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void EstimatesAreOptInAndDoNotChangePlaybackEvidenceOrQualification()
    {
        var snapshot = Snapshot();
        var selected = AnalyticsService.SelectEvents(snapshot);
        Assert.IsNull(WatchTimeService.Calculate(snapshot, selected, Now).Hours);
        Assert.AreEqual(2, WatchTimeService.Calculate(snapshot, selected, Now).MissingDurationPlays);

        var enabled = Enable(snapshot);
        var time = WatchTimeService.Calculate(enabled, AnalyticsService.SelectEvents(enabled), Now);
        Assert.AreEqual(2.5d, time.Hours);
        Assert.AreEqual(2.5d, time.EstimatedHours);
        Assert.IsNull(time.KnownHours);
        Assert.AreEqual(2, time.EstimatedPlays);
        Assert.AreEqual(0, time.MissingDurationPlays);
        Assert.AreEqual("Runtime estimates (full viewing assumed)", time.Source);
        Assert.IsTrue(snapshot.Events.All(play => play.ActiveSeconds is null && play.Evidence == EvidenceKind.NativeHistory));
        var titles = new AnalyticsService().Titles(enabled, new(), Now);
        Assert.AreEqual(0, titles.Sum(title => title.Plays), "Full-runtime estimates must not qualify a native play.");
        Assert.AreEqual(2, titles.Sum(title => title.RecordedPlays));
        Assert.AreEqual(2d, titles.Single(title => title.Item.Kind == MediaKind.Movie).WatchHours);
        Assert.AreEqual(0.5d, titles.Single(title => title.Item.Kind == MediaKind.Series).WatchHours, "Use the episode runtime, never the series runtime.");
    }

    [TestMethod]
    public void RepeatedRowsAreDeduplicatedButSeparateReplaysKeepTheirOwnRuntime()
    {
        var snapshot = Enable(Snapshot());
        var movie = snapshot.Events[0];
        snapshot = snapshot with
        {
            Events = [.. snapshot.Events, movie with { Id = "repeat-import" }, movie with { Id = "replay", ExternalEventId = "another-play", StartedAt = Now.AddDays(-2) }]
        };
        var time = WatchTimeService.Calculate(snapshot, AnalyticsService.SelectEvents(snapshot), Now);
        Assert.AreEqual(4.5d, time.Hours);
        Assert.AreEqual(3, time.EstimatedPlays);
        Assert.IsNull(time.KnownHours);
    }

    [TestMethod]
    public void MeasuredSessionsAndTautulliReplaceOverlappingEstimates()
    {
        var snapshot = Enable(Snapshot());
        var movie = snapshot.Events[0];
        var observed = movie with
        {
            Id = "observed",
            ExternalEventId = "sample",
            Evidence = EvidenceKind.ObservedSession,
            ActiveSeconds = 900,
            EndedAt = movie.StartedAt.AddMinutes(15)
        };
        snapshot = snapshot with
        {
            Events = [.. snapshot.Events, observed]
        };
        var selected = AnalyticsService.SelectEvents(snapshot);
        Assert.AreEqual(2, selected.Length);
        var time = WatchTimeService.Calculate(snapshot, selected, Now);
        Assert.AreEqual(0.75d, time.Hours);
        Assert.AreEqual(0.25d, time.KnownHours);
        Assert.AreEqual(0.5d, time.EstimatedHours);
        Assert.AreEqual(1, time.EstimatedPlays);

        var tautulli = new Connection { Id = "tautulli", Kind = ProviderKind.Tautulli, MediaServerConnectionId = "plex", DetailedHistoryFrom = Now.AddDays(-2), LastSuccessfulSync = Now };
        snapshot = snapshot with
        {
            Connections = [.. snapshot.Connections, tautulli],
            Users = [.. snapshot.Users, new() { Id = "t-user", ConnectionId = "tautulli", ExternalId = "42", PersonId = "person" }],
            Events = [.. snapshot.Events, movie with { Id = "detailed", ConnectionId = "tautulli", ExternalUserId = "42", Evidence = EvidenceKind.DetailedSession, ActiveSeconds = 1800 }]
        };
        var rich = WatchTimeService.Calculate(snapshot, AnalyticsService.SelectEvents(snapshot), Now);
        Assert.AreEqual(1d, rich.Hours);
        Assert.AreEqual(0.5d, rich.KnownHours);
        Assert.AreEqual(0.5d, rich.EstimatedHours, "The unmatched episode remains available after the movie's estimate is replaced.");
        Assert.AreEqual(1, rich.EstimatedPlays);
    }

    [TestMethod]
    public void AllTimeRuntimeEstimatesRemainPrimaryAndReportedTotalsStaySeparate()
    {
        var snapshot = Enable(Snapshot()) with
        {
            WatchTimes = [new() { Id = "stats", ConnectionId = "plex", ServerIdentity = "pms", ObservedAt = Now,
                Users = [new() { ExternalUserId = "1", MovieSeconds = 3600, SeriesSeconds = 7200 }] }]
        };
        var selected = AnalyticsService.SelectEvents(snapshot);
        var all = WatchTimeService.Calculate(snapshot, selected, Now);
        Assert.AreEqual(2.5d, all.Hours);
        Assert.IsNull(all.KnownHours);
        Assert.AreEqual(2.5d, all.EstimatedHours);
        Assert.AreEqual(2, all.EstimatedPlays);
        Assert.AreEqual(3d, all.PlexAllTimeHours);
        Assert.AreEqual("Runtime estimates (full viewing assumed)", all.Source);
        var recent = WatchTimeService.Calculate(snapshot, selected, Now, 30);
        Assert.AreEqual(2.5d, recent.EstimatedHours);
        Assert.AreEqual(3d, recent.PlexAllTimeHours);
        Assert.AreEqual(2.5d, new AnalyticsService().Titles(snapshot, new(), Now).Sum(title => title.WatchHours));
        var people = new AnalyticsService().People(snapshot, new(), Now, 30);
        Assert.AreEqual(2.5d, people.Single().WatchHours);
        Assert.AreEqual(2, people.Single().WatchTime.EstimatedPlays);
        var allPeople = new AnalyticsService().People(snapshot, new(), Now);
        Assert.AreEqual(2.5d, allPeople.Single().WatchHours);
        Assert.AreEqual(2, allPeople.Single().WatchTime.EstimatedPlays);

        var disabled = snapshot with
        {
            Connections = [.. snapshot.Connections.Select(connection => connection with { EstimateWatchTime = false })]
        };
        var reported = WatchTimeService.Calculate(disabled, selected, Now);
        Assert.AreEqual(3d, reported.Hours);
        Assert.AreEqual(3d, reported.KnownHours);
        Assert.IsNull(reported.EstimatedHours);
        Assert.AreEqual(0, reported.EstimatedPlays);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ReportedTotalsRemainTheFallbackWhenNoRuntimeEstimateContributes(bool measured)
    {
        var snapshot = Enable(Snapshot()) with
        {
            Sources = [],
            WatchTimes = [new() { Id = "stats", ConnectionId = "plex", ServerIdentity = "pms", ObservedAt = Now,
                Users = [new() { ExternalUserId = "1", MovieSeconds = 10800 }] }]
        };
        if (measured)
        {
            snapshot = snapshot with
            {
                Events = [.. snapshot.Events.Select(play => play with { ActiveSeconds = 900 })]
            };
        }
        var time = WatchTimeService.Calculate(snapshot, AnalyticsService.SelectEvents(snapshot), Now);
        Assert.AreEqual(3d, time.Hours);
        Assert.AreEqual(3d, time.KnownHours);
        Assert.IsNull(time.EstimatedHours);
        Assert.AreEqual(0, time.EstimatedPlays);
        Assert.AreEqual("Plex server totals (all time)", time.Source);
    }

    [TestMethod]
    public void AllTimeEstimatesReplaceOnlyTheirOwnServersReportedTotal()
    {
        var snapshot = Enable(Snapshot());
        var other = new Connection { Id = "other", Kind = ProviderKind.Plex, ServerIdentity = "other-server" };
        snapshot = snapshot with
        {
            Connections = [.. snapshot.Connections, other],
            Users = [.. snapshot.Users, new() { Id = "other-user", ConnectionId = "other", ExternalId = "1", PersonId = "person" }],
            Events = [.. snapshot.Events, snapshot.Events[0] with { Id = "other-play", ConnectionId = "other", MediaServerConnectionId = "other", ExternalEventId = "other-play", ActiveSeconds = 3600 }],
            WatchTimes = [new() { Id = "stats", ConnectionId = "plex", ServerIdentity = "pms", ObservedAt = Now,
                    Users = [new() { ExternalUserId = "1", MovieSeconds = 10800 }] },
                new() { Id = "other-stats", ConnectionId = "other", ServerIdentity = "other-server", ObservedAt = Now,
                    Users = [new() { ExternalUserId = "1", MovieSeconds = 18000 }] }]
        };
        var time = WatchTimeService.Calculate(snapshot, AnalyticsService.SelectEvents(snapshot), Now);
        Assert.AreEqual(7.5d, time.Hours, "Use 2.5 estimated hours on Plex and 5 reported hours on the other server, without adding overlapping totals or sessions.");
        Assert.AreEqual(5d, time.KnownHours);
        Assert.AreEqual(2.5d, time.EstimatedHours);
        Assert.AreEqual(2, time.EstimatedPlays);
        Assert.AreEqual(8d, time.PlexAllTimeHours, "Reported totals stay separately scoped for comparison.");
    }

    [TestMethod]
    public void AllTimeSourceSelectionUsesOnlyTheRequestedPersonsEstimates()
    {
        var snapshot = Enable(Snapshot());
        snapshot = snapshot with
        {
            People = [.. snapshot.People, new() { Id = "other", Name = "Another viewer" }],
            Users = [.. snapshot.Users, new() { Id = "other-user", ConnectionId = "plex", ExternalId = "42", PersonId = "other" }],
            Events = [.. snapshot.Events, snapshot.Events[0] with { Id = "other-play", ExternalUserId = "42", ExternalEventId = "other-play", ActiveSeconds = 1800 }],
            WatchTimes = [new() { Id = "stats", ConnectionId = "plex", ServerIdentity = "pms", ObservedAt = Now,
                Users = [new() { ExternalUserId = "1", MovieSeconds = 10800 }, new() { ExternalUserId = "42", MovieSeconds = 18000 }] }]
        };
        var selected = AnalyticsService.SelectEvents(snapshot);
        var estimated = WatchTimeService.Calculate(snapshot, selected, Now, personId: "person");
        Assert.AreEqual(2.5d, estimated.Hours);
        Assert.AreEqual(2, estimated.EstimatedPlays);
        Assert.AreEqual(3d, estimated.PlexAllTimeHours);
        var reported = WatchTimeService.Calculate(snapshot, selected, Now, personId: "other");
        Assert.AreEqual(5d, reported.Hours);
        Assert.AreEqual(0, reported.EstimatedPlays, "Another person's native plays must not change this person's duration source.");
        Assert.AreEqual(5d, reported.PlexAllTimeHours);
    }

    [TestMethod]
    public async Task DashboardRetainsRealEstimateMetadataAcrossAllTimeAndRollingRequests()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var connection = fixture.Connection("plex") with
        {
            ServerIdentity = "pms",
            EstimateWatchTime = true
        };
        await fixture.Store.WriteAsync(connection);
        await fixture.SeedAsync(fixture.Movie("plex") with
        {
            RuntimeSeconds = 7200
        });
        await fixture.Store.WriteAsync(new Person { Id = "viewer", Name = "Viewer" });
        await fixture.Store.WriteAsync(new ExternalUser { Id = "user", ConnectionId = "plex", ExternalId = "1", PersonId = "viewer" });
        var play = new PlayEvent
        {
            Id = "recent",
            ConnectionId = "plex",
            MediaServerConnectionId = "plex",
            ExternalItemId = "1",
            ExternalUserId = "1",
            ExternalEventId = "recent",
            StartedAt = fixture.Now.AddDays(-2),
            Evidence = EvidenceKind.NativeHistory
        };
        await fixture.Store.WriteManyAsync([play, play with { Id = "old", ExternalEventId = "old", StartedAt = fixture.Now.AddDays(-400) }]);
        await fixture.Store.WriteAsync(new ServerWatchTime
        {
            Id = "stats",
            ConnectionId = "plex",
            ServerIdentity = "pms",
            ObservedAt = fixture.Now,
            Users = [new() { ExternalUserId = "1", MovieSeconds = 25200 }]
        });
        var accounts = fixture.CurrentPerson;
        var controller = new DashboardController(fixture.Queries, accounts)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, "admin")], "test"))
                }
            }
        };
        foreach (var days in new int?[] { null, 365, 30 })
        {
            var response = (OkObjectResult)await controller.DashboardAsync(days, default);
            var dashboard = JsonSerializer.SerializeToElement(response.Value, ModelJson.Options);
            var time = dashboard.GetProperty("watchTime");
            Assert.AreEqual(days is null ? 4d : 2d, dashboard.GetProperty("watchHours").GetDouble());
            Assert.AreEqual(days is null ? 2 : 1, time.GetProperty("estimatedPlays").GetInt32());
            Assert.AreEqual(7d, time.GetProperty("plexAllTimeHours").GetDouble());
            Assert.AreEqual("Runtime estimates (full viewing assumed)", time.GetProperty("source").GetString());
            Assert.AreEqual(days is null ? 2 : 1, dashboard.GetProperty("topPeople")[0].GetProperty("watchTime").GetProperty("estimatedPlays").GetInt32());
        }
        await fixture.Store.WriteAsync(connection with
        {
            EstimateWatchTime = false
        });
        var disabled = (OkObjectResult)await controller.DashboardAsync(null, default);
        var plain = JsonSerializer.SerializeToElement(disabled.Value, ModelJson.Options);
        Assert.AreEqual(7d, plain.GetProperty("watchHours").GetDouble());
        Assert.AreEqual(0, plain.GetProperty("watchTime").GetProperty("estimatedPlays").GetInt32());
    }

    [TestMethod]
    public void RuntimeFromHistorySurvivesMissingCatalogAndDoesNotBecomeMeasuredDuration()
    {
        var snapshot = Enable(Snapshot());
        var play = snapshot.Events[0] with
        {
            ExternalItemId = "removed",
            RuntimeSeconds = 3600
        };
        snapshot = snapshot with
        {
            Events = [play]
        };
        var time = WatchTimeService.Calculate(snapshot, AnalyticsService.SelectEvents(snapshot), Now);
        Assert.AreEqual(1d, time.EstimatedHours);
        Assert.IsNull(time.KnownHours);
        Assert.IsNull(play.ActiveSeconds);
        var zero = play with
        {
            ActiveSeconds = 0
        };
        var measured = new SessionWatchTimeCalculator(snapshot).Calculate([zero]);
        Assert.AreEqual(0d, measured.Hours, "A measured zero must not be replaced by a full runtime.");
        Assert.AreEqual(0, measured.EstimatedPlays);
    }

    [DataTestMethod]
    [DataRow(null)]
    [DataRow(0d)]
    [DataRow(-1d)]
    [DataRow(double.NaN)]
    [DataRow(double.PositiveInfinity)]
    public void MissingOrInvalidRuntimesRemainUnknown(double? runtime)
    {
        var snapshot = Enable(Snapshot());
        snapshot = snapshot with
        {
            Sources = [.. snapshot.Sources.Select(source => source with { RuntimeSeconds = runtime })],
            Events = [.. snapshot.Events.Select(play => play with { RuntimeSeconds = runtime })],
            Counters = [new() { Id = "counter", ConnectionId = "plex", ExternalItemId = "movie", ExternalUserId = "1", PlayCount = 500 }]
        };
        var time = WatchTimeService.Calculate(snapshot, AnalyticsService.SelectEvents(snapshot), Now);
        Assert.IsNull(time.Hours, "Counters and series/other-copy runtimes cannot fill missing playback duration.");
        Assert.IsNull(time.EstimatedHours);
        Assert.AreEqual(2, time.MissingDurationPlays);
    }

    [TestMethod]
    public void PeriodPersonLibraryProviderAndDisabledConnectionFiltersApplyToEstimates()
    {
        var snapshot = Enable(Snapshot());
        Assert.IsNull(WatchTimeService.Calculate(snapshot, AnalyticsService.SelectEvents(snapshot), Now, personId: "other").Hours);
        Assert.IsNull(WatchTimeService.Calculate(snapshot, AnalyticsService.SelectEvents(snapshot), Now.AddDays(60), 30).Hours);
        var movies = snapshot with
        {
            Connections = [snapshot.Connections[0] with { LibraryIds = ["movies"] }]
        };
        Assert.AreEqual(2d, WatchTimeService.Calculate(movies, AnalyticsService.SelectEvents(movies), Now).Hours);
        foreach (var connection in new[] { snapshot.Connections[0] with { Kind = ProviderKind.Jellyfin }, snapshot.Connections[0] with { Enabled = false } })
        {
            var changed = snapshot with
            {
                Connections = [connection]
            };
            Assert.IsNull(WatchTimeService.Calculate(changed, AnalyticsService.SelectEvents(changed), Now).Hours);
        }
        var missing = snapshot with
        {
            Sources = []
        };
        Assert.IsNull(WatchTimeService.Calculate(missing, AnalyticsService.SelectEvents(missing), Now).Hours);
    }

    [TestMethod]
    public async Task ConnectionOptionDefaultsToFalsePersistsAndRejectsOtherProviders()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var controller = new ConnectionsController(fixture.Gate, fixture.Store, new ReportingRuntime(false), fixture.Cleanup, fixture.Sync, new PlainSecrets(), fixture.PlexSetup, new LibraryAccessService(fixture.Store, new DavidHome.Lensarr.Storage.Sqlite.SqliteLibraryAccessQueries(fixture.DatabasePath), fixture.Clock, new(false), fixture.Gate))
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        var input = JsonSerializer.Deserialize<ConnectionInput>("""{"kind":"plex","baseUrl":"http://local.test","enabled":false,"libraryIds":[],"storageRoots":[]}""", ModelJson.Options)!;
        Assert.IsFalse(input.EstimateWatchTime);
        await controller.SaveConnectionAsync("plex", input with
        {
            EstimateWatchTime = true
        }, default);
        Assert.IsTrue((await fixture.Store.ReadAsync<Connection>("plex"))!.EstimateWatchTime);
        var response = (OkObjectResult)await controller.ListAsync(default);
        Assert.IsTrue(JsonSerializer.SerializeToElement(response.Value, ModelJson.Options)[0].GetProperty("estimateWatchTime").GetBoolean());
        await controller.SaveConnectionAsync("jf", input with
        {
            Kind = ProviderKind.Jellyfin,
            EstimateWatchTime = true
        }, default);
        Assert.IsTrue((await fixture.Store.ReadAsync<Connection>("jf"))!.EstimateWatchTime);
        await controller.SaveConnectionAsync("jf", input with
        {
            Kind = ProviderKind.Jellyfin
        }, default);
        Assert.IsFalse((await fixture.Store.ReadAsync<Connection>("jf"))!.EstimateWatchTime);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => controller.SaveConnectionAsync("tautulli", input with { Kind = ProviderKind.Tautulli, EstimateWatchTime = true }, default));
        await controller.SaveConnectionAsync("plex", input, default);
        Assert.IsFalse((await fixture.Store.ReadAsync<Connection>("plex"))!.EstimateWatchTime);
    }

    [TestMethod]
    public async Task EstimatesReachTitleAndViewerResponsesWithoutChangingCleanupEligibility()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex") with
        {
            EstimateWatchTime = true
        });
        await fixture.SeedAsync(fixture.Movie("plex") with
        {
            RuntimeSeconds = 7200
        });
        await fixture.Store.WriteAsync(new Person { Id = "viewer", Name = "Viewer" });
        await fixture.Store.WriteAsync(new ExternalUser { Id = "user", ConnectionId = "plex", ExternalId = "1", PersonId = "viewer" });
        await fixture.Store.WriteAsync(new PlayEvent
        {
            Id = "play",
            ConnectionId = "plex",
            MediaServerConnectionId = "plex",
            ExternalItemId = "1",
            ExternalUserId = "1",
            ExternalEventId = "play",
            StartedAt = fixture.Now.AddDays(-400),
            Evidence = EvidenceKind.NativeHistory
        });
        var snapshot = await fixture.Catalog.ReadAsync();
        var off = snapshot with
        {
            Connections = [.. snapshot.Connections.Select(connection => connection with { EstimateWatchTime = false })]
        };
        foreach (var maximum in new[] { 0, 1 })
        {
            var policy = new CleanupPolicy { MaximumPlays = maximum };
            var before = fixture.Cleanup.Evaluate(off, new(), policy, [], fixture.Now).Single();
            var after = fixture.Cleanup.Evaluate(snapshot, new(), policy, [], fixture.Now).Single();
            Assert.AreEqual(maximum == 1, after.Eligible);
            Assert.AreEqual(before.Eligible, after.Eligible);
            CollectionAssert.AreEqual(before.Reasons, after.Reasons);
            Assert.AreEqual(0, after.Metrics.Plays);
            Assert.AreEqual(0, after.Metrics.Completions);
            Assert.AreEqual(2d, after.Metrics.WatchTime.EstimatedHours);
        }

        var controller = new LibraryController(fixture.Queries)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        var titles = (OkObjectResult)await controller.LibraryAsync(new());
        var title = JsonSerializer.SerializeToElement(titles.Value, ModelJson.Options).GetProperty("items")[0];
        Assert.AreEqual(2d, title.GetProperty("watchTime").GetProperty("estimatedHours").GetDouble());
        var response = (OkObjectResult)await controller.WatchersAsync(snapshot.Titles.Single().Key, new(), default);
        var viewer = JsonSerializer.SerializeToElement(response.Value, ModelJson.Options).GetProperty("items")[0];
        Assert.AreEqual(2d, viewer.GetProperty("watchHours").GetDouble());
        Assert.AreEqual(1, viewer.GetProperty("watchTime").GetProperty("estimatedPlays").GetInt32());
    }

    private static LibrarySnapshot Enable(LibrarySnapshot snapshot) => snapshot with
    {
        Connections =
        [.. snapshot.Connections.Select(connection => connection with { EstimateWatchTime = true })]
    };

    private static LibrarySnapshot Snapshot()
    {
        var movie = new SourceItem { Id = Identity.For("plex", "movie"), ConnectionId = "plex", ExternalId = "movie", Kind = MediaKind.Movie, LibraryId = "movies", RuntimeSeconds = 7200 };
        var series = new SourceItem { Id = Identity.For("plex", "series"), ConnectionId = "plex", ExternalId = "series", Kind = MediaKind.Series, LibraryId = "tv", RuntimeSeconds = 999999 };
        var episode = new SourceItem { Id = Identity.For("plex", "episode"), ConnectionId = "plex", ExternalId = "episode", Kind = MediaKind.Episode, SeriesExternalId = "series", LibraryId = "tv", RuntimeSeconds = 1800 };
        var play = new PlayEvent { Id = "movie-play", ConnectionId = "plex", MediaServerConnectionId = "plex", ExternalItemId = "movie", ExternalUserId = "1", ExternalEventId = "movie-play", StartedAt = Now.AddDays(-1), Evidence = EvidenceKind.NativeHistory };
        return new LibrarySnapshot([new() { Id = "plex", Kind = ProviderKind.Plex, ServerIdentity = "pms" }], [movie, series, episode],
            [new() { Key = "film", Kind = MediaKind.Movie, Sources = [movie], Leaves = [movie] }, new() { Key = "show", Kind = MediaKind.Series, Sources = [series], Leaves = [episode] }],
            [new() { Id = "user", ConnectionId = "plex", ExternalId = "1", PersonId = "person" }], [new() { Id = "person", Name = "Viewer" }],
            [play, play with { Id = "episode-play", ExternalEventId = "episode-play", ExternalItemId = "episode", StartedAt = Now.AddHours(-1) }], [], [], [],
            [new() { Id = "film", SourceItemIds = [movie.Id] }, new() { Id = "show", SourceItemIds = [series.Id] }]);
    }
}
