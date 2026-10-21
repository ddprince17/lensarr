using System.Net;
using System.Text;
using System.Text.Json;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Integrations;
using DavidHome.MediaLibrary.Reporting.Integrations.Plex;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class PlexWatchTimeImportTests
{
    [TestMethod]
    public async Task NativeHistoryRuntimeRemainsSeparateAndSupportsOptInEstimatesAcrossRepeatedImports()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex") with
        {
            LastSuccessfulSync = null,
            EstimateWatchTime = true
        });
        using var handler = new ResponseHandler(PlexImportPayloads.Read);
        using var client = new HttpClient(handler, false);
        var sync = Sync(fixture, client);

        await sync.RefreshAsync();
        await sync.RefreshAsync();

        var snapshot = await fixture.Catalog.ReadAsync();
        Assert.AreEqual(205, snapshot.Events.Length);
        Assert.IsTrue(snapshot.Events.All(play => play.RuntimeSeconds == 5400 && play.ActiveSeconds is null && play.Evidence == EvidenceKind.NativeHistory));
        Assert.IsTrue(snapshot.Sources.All(source => source.RuntimeSeconds is null), "The fixture intentionally supplies runtime only on history rows.");
        var time = WatchTimeService.Calculate(snapshot, AnalyticsService.SelectEvents(snapshot), fixture.Now);
        Assert.AreEqual(307.5d, time.EstimatedHours);
        Assert.AreEqual(205, time.EstimatedPlays);
        Assert.IsNull(time.KnownHours);
        Assert.AreEqual(0, fixture.Analytics.Titles(snapshot, new(), fixture.Now).Single().Plays);
        var disabled = snapshot with
        {
            Connections = [.. snapshot.Connections.Select(connection => connection with { EstimateWatchTime = false })]
        };
        Assert.IsNull(WatchTimeService.Calculate(disabled, AnalyticsService.SelectEvents(disabled), fixture.Now).Hours);
    }

    [TestMethod]
    public async Task PlexDurationSnapshotsUseYearBucketsSecondsAndVerifiedOwnerWithoutAddingPlays()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex") with
        {
            LastSuccessfulSync = null
        });
        var statisticsRequests = 0;
        using var handler = new ResponseHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath != "/statistics/media")
            {
                return PlexImportPayloads.Read(request);
            }
            statisticsRequests++;
            Assert.AreEqual("?timespan=0", request.RequestUri.Query, "Statistics are independent of the incremental history cursor.");
            return PlexWatchTimePayloads.Statistics;
        });
        using var client = new HttpClient(handler, false);
        var sync = Sync(fixture, client);

        await sync.RefreshAsync();
        await sync.RefreshAsync();

        Assert.AreEqual(2, statisticsRequests);
        var snapshot = await fixture.Catalog.ReadAsync();
        Assert.AreEqual(205, snapshot.Events.Length);
        Assert.AreEqual(1, snapshot.WatchTimes.Length, "Repeated imports replace a server snapshot instead of adding its totals.");
        Assert.AreEqual(7, snapshot.WatchTimes.Single().BucketCount);
        Assert.IsFalse(snapshot.Users.Any(user => user.ExternalId == "100"), "The cloud owner must resolve to local account one.");
        Assert.IsTrue((await fixture.Store.ReadAllAsync<SyncRun>()).All(run => run.Counts.WatchTimeBuckets == 7 && run.Counts.PlaybackRecords == 205));
        var people = fixture.Analytics.People(snapshot, new(), fixture.Now);
        var owner = people.Single(person => person.Person.Name == "Owner");
        Assert.AreEqual(3d, owner.WatchHours);
        Assert.AreEqual(1d, owner.WatchTime.PlexAllTimeMovieHours);
        Assert.AreEqual(2d, owner.WatchTime.PlexAllTimeSeriesHours);
        Assert.AreEqual(1, owner.RecordedPlays);
        var friend = people.Single(person => person.Person.Name == "Friend");
        Assert.AreEqual(4d, friend.WatchHours);
        Assert.AreEqual(202, friend.RecordedPlays);
        Assert.AreEqual(0d, people.Single(person => person.Person.Name == "Kids").WatchHours);
        Assert.AreEqual(1d, people.Single(person => person.Person.Name == "Statistics viewer").WatchHours);
        Assert.IsNull(fixture.Analytics.Titles(snapshot, new(), fixture.Now).Single().WatchHours, "Server totals cannot supply per-title duration.");
        var recent = fixture.Analytics.People(snapshot, new(), fixture.Now, 30).Single(person => person.Person.Name == "Owner");
        Assert.IsNull(recent.WatchHours, "All-time duration must not become a rolling 30-day total.");
        Assert.AreEqual(3d, recent.WatchTime.PlexAllTimeHours);
        Assert.AreEqual(8d, WatchTimeService.Calculate(snapshot, AnalyticsService.SelectEvents(snapshot), fixture.Now).Hours);
    }

    [DataTestMethod]
    [DataRow(401)]
    [DataRow(403)]
    [DataRow(404)]
    [DataRow(503)]
    [DataRow(200)]
    public async Task OptionalStatisticsFailureRetainsThePreviousTotalsAndRefreshDate(int statusCode)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex") with
        {
            LastSuccessfulSync = null,
            SecretCiphertext = "private-token"
        });
        var fail = false;
        using var handler = new TestHttpHandler((request, _) =>
        {
            var statistics = request.RequestUri!.AbsolutePath == "/statistics/media";
            return Task.FromResult(new HttpResponseMessage(statistics && fail ? (HttpStatusCode)statusCode : HttpStatusCode.OK)
            {
                Content = new StringContent(statistics ? fail ? "private-token" : PlexWatchTimePayloads.Statistics : PlexImportPayloads.Read(request), Encoding.UTF8, "application/json")
            });
        });
        using var client = new HttpClient(handler, false);
        var sync = Sync(fixture, client);
        await sync.RefreshAsync();
        var before = (await fixture.Store.ReadAllAsync<ServerWatchTime>()).Single();
        fail = true;

        await sync.RefreshAsync();

        var after = (await fixture.Store.ReadAllAsync<ServerWatchTime>()).Single();
        Assert.AreEqual(before.ObservedAt, after.ObservedAt);
        Assert.AreEqual(before.Users.Sum(user => user.MovieSeconds + user.SeriesSeconds), after.Users.Sum(user => user.MovieSeconds + user.SeriesSeconds));
        Assert.AreEqual(205, (await fixture.Store.ReadAllAsync<PlayEvent>()).Length);
        var connection = (await fixture.Store.ReadAllAsync<Connection>()).Single();
        Assert.IsNull(connection.Error);
        Assert.IsTrue(connection.Warnings.Any(warning => warning.Contains("watch-time totals")));
        Assert.IsFalse(connection.Warnings.Any(warning => warning.Contains("private-token")));
        var runs = await fixture.Store.ReadAllAsync<SyncRun>();
        Assert.IsTrue(runs.All(run => run.Status == SyncRunStatus.Succeeded));
        Assert.AreEqual(0, runs.OrderByDescending(run => run.StartedAt).First().Counts.WatchTimeBuckets);
    }

    [DataTestMethod]
    [DataRow("{\"MediaContainer\":{}}")]
    [DataRow("{\"MediaContainer\":{\"size\":10,\"StatisticsMedia\":[]}}")]
    [DataRow("{\"MediaContainer\":{\"StatisticsMedia\":[null]}}")]
    [DataRow("{\"MediaContainer\":{\"StatisticsMedia\":[{\"accountID\":1,\"deviceID\":1,\"at\":1767225600,\"timespan\":0,\"metadataType\":1}]}}")]
    [DataRow("{\"MediaContainer\":{\"StatisticsMedia\":[{\"accountID\":1,\"deviceID\":1,\"at\":1767225600,\"timespan\":0,\"metadataType\":1,\"duration\":-10}]}}")]
    [DataRow("{\"MediaContainer\":{\"totalSize\":2,\"StatisticsMedia\":[{\"accountID\":1,\"deviceID\":1,\"at\":1767225600,\"timespan\":0,\"metadataType\":1,\"duration\":3600}]}}")]
    public async Task InvalidOrRepeatedStatisticsPagesDoNotInventZeroHoursOrFailHistory(string payload)
    {
        using var handler = new ResponseHandler(request => request.RequestUri!.AbsolutePath == "/statistics/media" ? payload : PlexImportPayloads.Read(request));
        using var client = new HttpClient(handler, false);
        var connector = Connector(client);
        var result = await connector.ReadAsync(new Connection { Id = "plex", BaseUrl = "http://local.test" }, null, default);

        Assert.IsNull(result.WatchTime);
        Assert.AreEqual(205, result.Events.Count);
        Assert.IsTrue(result.Warnings.Any(warning => warning.Contains("watch-time totals")));
    }

    [TestMethod]
    public async Task ExplicitStatisticsPaginationIsCompletedBeforePublishingTotals()
    {
        var starts = new List<int>();
        using var handler = new ResponseHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath != "/statistics/media")
            {
                return PlexImportPayloads.Read(request);
            }
            var start = request.Headers.TryGetValues("X-Plex-Container-Start", out var values) ? int.Parse(values.Single()) : 0;
            starts.Add(start);
            var type = start == 0 ? 1 : 4;
            return JsonSerializer.Serialize(new
            {
                MediaContainer = new
                {
                    size = 1,
                    totalSize = 2,
                    StatisticsMedia = new[] { new { accountID = 100, deviceID = 1, at = 1767225600, timespan = 0, metadataType = type, duration = 3600 } }
                }
            });
        });
        using var client = new HttpClient(handler, false);
        var result = await Connector(client).ReadAsync(new Connection { Id = "plex", BaseUrl = "http://local.test" }, null, default);

        CollectionAssert.AreEqual(new[] { 0, 1 }, starts);
        Assert.IsNotNull(result.WatchTime);
        Assert.AreEqual(2, result.WatchTime.BucketCount);
        var owner = result.WatchTime.Users.Single();
        Assert.AreEqual("1", owner.ExternalUserId);
        Assert.AreEqual(3600L, owner.MovieSeconds);
        Assert.AreEqual(3600L, owner.SeriesSeconds);
    }

    [TestMethod]
    public async Task ACompleteEmptySnapshotReplacesOldTotalsWithoutRemovingHistory()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex") with
        {
            LastSuccessfulSync = null
        });
        var empty = false;
        using var handler = new ResponseHandler(request => request.RequestUri!.AbsolutePath == "/statistics/media" && !empty ? PlexWatchTimePayloads.Statistics : PlexImportPayloads.Read(request));
        using var client = new HttpClient(handler, false);
        var sync = Sync(fixture, client);
        await sync.RefreshAsync();
        empty = true;

        await sync.RefreshAsync();

        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<ServerWatchTime>()).Single().Users.Length);
        Assert.AreEqual(205, (await fixture.Store.ReadAllAsync<PlayEvent>()).Length);
    }

    [TestMethod]
    public async Task StatisticsCancellationAndProgrammingErrorsPropagate()
    {
        using var cancellation = new CancellationTokenSource();
        var cancel = false;
        using var handler = new TestHttpHandler((request, ct) =>
        {
            if (request.RequestUri!.AbsolutePath == "/statistics/media")
            {
                if (cancel)
                {
                    cancellation.Cancel();
                    ct.ThrowIfCancellationRequested();
                }
                throw new InvalidOperationException("Programming error");
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(PlexImportPayloads.Read(request), Encoding.UTF8, "application/json") });
        });
        using var client = new HttpClient(handler, false);
        var connection = new Connection { Id = "plex", BaseUrl = "http://local.test" };
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => Connector(client).ReadAsync(connection, null, default));
        cancel = true;
        try
        {
            await Connector(client).ReadAsync(connection, null, cancellation.Token);
            Assert.Fail("Caller cancellation must propagate.");
        }
        catch (OperationCanceledException)
        {
            Assert.IsTrue(cancellation.IsCancellationRequested);
        }
    }

    private static PlexConnector Connector(HttpClient client) => new(new PlatformHttp(client, new PlainSecrets()), new PlexUserDirectoryClient(client, new PlainSecrets()), NullLogger<PlexConnector>.Instance, FakeExceptionDiagnostics.Instance);

    private static SyncService Sync(TestFixture fixture, HttpClient client) => new(fixture.Store, fixture.Catalog, fixture.Gate,
        [Connector(client)], new(false), fixture.SyncStatus, fixture.History, NullLogger<SyncService>.Instance, FakeExceptionDiagnostics.Instance);
}
