using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.AspNetCore.WebUtilities;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class JellyfinImportTests
{
    [TestMethod]
    public async Task ImportRetainsEveryItemCounterHistoryRecordAndImageReferenceWithFewerSmallerRequests()
    {
        using var fixture = new JellyfinImportFixture { Movies = 3, Series = 2, Episodes = 2501, Users = 6, IncludeOtherLibrary = true };

        var snapshot = await fixture.Connector.ReadAsync(fixture.Connection with
        {
            LibraryIds = ["library"]
        }, null, default);

        Assert.AreEqual(2506, snapshot.Items.Count);
        Assert.AreEqual(2504 * 6, snapshot.Counters.Count);
        Assert.AreEqual(12, snapshot.Events.Count);
        Assert.AreEqual(6, snapshot.Users.Count);
        Assert.IsTrue(snapshot.CatalogComplete);
        var movie = snapshot.Items.Single(item => item.ExternalId == "movie1");
        Assert.AreEqual("Movie 1", movie.Title);
        Assert.AreEqual(2018, movie.Year);
        CollectionAssert.AreEqual(new[] { "Animation", "Family" }, movie.Genres);
        CollectionAssert.AreEqual(new[] { "Preserve" }, movie.Tags);
        Assert.AreEqual("PG", movie.ContentRating);
        Assert.AreEqual("1", movie.ProviderIds["tmdb"]);
        Assert.AreEqual(3600d, movie.RuntimeSeconds);
        Assert.AreEqual(DateTimeOffset.Parse("2019-02-03T10:00:00Z", CultureInfo.InvariantCulture), movie.SourceAddedAt);
        Assert.AreEqual("/media/movie1.mkv", movie.Files.Single().Path);
        Assert.AreEqual(123456789L, movie.Files.Single().SizeBytes);
        Assert.AreEqual("poster-movie1", movie.Poster!.Revision);
        Assert.IsTrue(snapshot.Users.All(user => user.Avatar?.Revision == "avatar-" + user.ExternalId[4..]));
        Assert.IsTrue(snapshot.Items.Where(item => item.Kind == MediaKind.Episode).All(item => item.SeriesExternalId == "series0" && item.SeasonNumber == 1));
        var zero = snapshot.Counters.Single(counter => counter.ExternalItemId == "movie0" && counter.ExternalUserId == "user0");
        Assert.AreEqual(0, zero.PlayCount);
        Assert.IsNull(zero.LastPlayedAt);
        Assert.IsTrue(zero.HasResumePosition);
        var played = snapshot.Counters.Single(counter => counter.ExternalItemId == "episode2499" && counter.ExternalUserId == "user5");
        Assert.AreEqual(4, played.PlayCount);
        Assert.AreEqual("user-data-episode2499", played.ProviderItemKey);
        Assert.AreEqual(DateTimeOffset.Parse("2026-10-01T10:00:00Z", CultureInfo.InvariantCulture), played.LastPlayedAt);
        Assert.IsTrue(played.HasResumePosition);
        Assert.AreEqual(Identity.For("jellyfin", "counter", "episode2499", "user5"), played.Id);
        Assert.IsTrue(snapshot.Events.All(play => play.ActiveSeconds == 3600 && play.Evidence == EvidenceKind.DetailedSession));
        Assert.AreEqual(6, snapshot.Events.Count(play => play.StartedAt.Year == 2020));
        Assert.IsTrue(snapshot.DetailedHistoryFrom < DateTimeOffset.Parse("2020-01-02", CultureInfo.InvariantCulture));

        var itemRequests = fixture.Requests.Where(uri => uri.AbsolutePath.EndsWith("/Items")).Select(uri => QueryHelpers.ParseQuery(uri.Query)).ToArray();
        Assert.IsTrue(itemRequests.All(query => query["parentId"] == "library"));
        var catalog = itemRequests.Where(query => !query.ContainsKey("userId")).ToArray();
        var counters = itemRequests.Where(query => query.ContainsKey("userId")).ToArray();
        Assert.AreEqual(11, catalog.Length);
        Assert.AreEqual(18, counters.Length);
        Assert.IsTrue(catalog.All(query => query["fields"].ToString().Contains("MediaSources") && query["enableUserData"] == "false"));
        Assert.IsTrue(counters.All(query => !query.ContainsKey("fields") && query["enableImages"] == "false" &&
            query["enableUserData"] == "true" && query["includeItemTypes"] == "Movie,Episode" && query["limit"] == "1000"));
        Assert.AreEqual(3, counters.Count(query => query["userId"] == "user5"));
        Assert.IsFalse(fixture.Requests.Any(uri => uri.AbsolutePath.Contains("2000-01-01")));
        Assert.IsTrue(fixture.Requests.Single(uri => uri.AbsolutePath.EndsWith("/PlayActivity")).Query.Contains("days=3652"));
        Assert.AreEqual(12, fixture.Requests.Count(uri => uri.AbsolutePath.EndsWith("/GetItems")));
    }

    [DataTestMethod]
    [DataRow("counters")]
    [DataRow("history")]
    public async Task IndependentReadsOverlapAtMostFourAtATimeAndKeepDeterministicResults(string phase)
    {
        using var fixture = new JellyfinImportFixture();
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = 0;
        fixture.BeforeResponseAsync = async (request, ct) =>
        {
            if (!InPhase(request.RequestUri!, phase))
            {
                return;
            }

            if (Interlocked.Increment(ref entered) == 4)
            {
                reached.TrySetResult();
            }

            await reached.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        };

        var snapshot = await fixture.Connector.ReadAsync(fixture.Connection, null, default);

        Assert.AreEqual(4, fixture.PeakRequests);
        Assert.AreEqual(0, fixture.ActiveRequests);
        Assert.IsTrue(entered > 4);
        CollectionAssert.AreEqual(Enumerable.Range(0, 6).Select(index => "user" + index).ToArray(),
            snapshot.Counters.Select(counter => counter.ExternalUserId).Distinct().ToArray());
        CollectionAssert.AreEqual(Enumerable.Range(0, 6).SelectMany(index => fixture.HistoryDates.Select(date => "user" + index + ":" + date)).ToArray(),
            snapshot.Events.Select(play => play.ExternalEventId["plugin:".Length..]).ToArray());
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ServerCappedPagesAndMissingTotalsDoNotTruncateImports(bool omitTotals)
    {
        using var fixture = new JellyfinImportFixture { Episodes = 253, Users = 2, ServerPageLimit = 73, OmitTotals = omitTotals };

        var snapshot = await fixture.Connector.ReadAsync(fixture.Connection with
        {
            ImportPlaybackReporting = false
        }, null, default);

        Assert.AreEqual(256, snapshot.Items.Count);
        Assert.AreEqual(255 * 2, snapshot.Counters.Count);
        var expectedOffsets = omitTotals ? new[] { 0, 73, 146, 219, 255 } : [0, 73, 146, 219];
        var offsets = fixture.Requests.Where(uri => InPhase(uri, "counters"))
            .Select(uri => QueryHelpers.ParseQuery(uri.Query)).Where(query => query["userId"] == "user0")
            .Select(query => int.Parse(query["startIndex"].ToString(), CultureInfo.InvariantCulture)).ToArray();
        CollectionAssert.AreEqual(expectedOffsets, offsets);
        Assert.IsFalse(fixture.Requests.Any(uri => uri.AbsolutePath.Contains("user_usage_stats")));
    }

    [TestMethod]
    public async Task EverySyncRefreshesZeroAndResetCountersUsingTheSameStableIdentifiers()
    {
        using var fixture = new JellyfinImportFixture { Episodes = 1002, Users = 2 };
        var before = await fixture.Connector.ReadAsync(fixture.Connection, null, default);
        fixture.ResetCounters = true;

        var after = await fixture.Connector.ReadAsync(fixture.Connection with
        {
            PlaybackHistoryVersion = before.PlaybackHistoryVersion!.Value
        }, DateTimeOffset.UtcNow.AddDays(-2), default);

        CollectionAssert.AreEqual(before.Counters.Select(counter => counter.Id).ToArray(), after.Counters.Select(counter => counter.Id).ToArray());
        Assert.IsTrue(before.Counters.Any(counter => counter.PlayCount > 0));
        Assert.IsTrue(after.Counters.All(counter => counter.PlayCount == 0 && counter.LastPlayedAt is null && !counter.HasResumePosition));
        Assert.AreEqual(2008, after.Counters.Count);
        Assert.IsFalse(fixture.Requests.Where(uri => InPhase(uri, "counters")).Any(uri => uri.Query.Contains("isPlayed", StringComparison.OrdinalIgnoreCase)));
        var historyRequests = fixture.Requests.Where(uri => uri.AbsolutePath.EndsWith("/PlayActivity")).ToArray();
        Assert.IsTrue(historyRequests[0].Query.Contains("days=3652"));
        Assert.IsTrue(historyRequests[1].Query.Contains("days=4"));
        Assert.AreEqual(2, after.Events.Count);
    }

    [DataTestMethod]
    [DataRow("counters", 503)]
    [DataRow("history", 404)]
    [DataRow("history", 200)]
    public async Task FailedConcurrentReadsRetainThePreviousCompletedImport(string phase, int status)
    {
        await using var stored = new TestFixture();
        using var fixture = new JellyfinImportFixture();
        await stored.InitializeAsync();
        var connection = fixture.Connection with
        {
            LastSuccessfulSync = stored.Now.AddDays(-1)
        };
        await stored.Store.WriteAsync(connection);
        var original = stored.Movie("jellyfin", "original");
        await stored.SeedAsync(original);
        await stored.Store.WriteAsync(new PlayEvent { Id = "previous-play", ConnectionId = "jellyfin", ExternalItemId = "original", ActiveSeconds = 3600 });
        await stored.Store.WriteAsync(new UsageCounter { Id = "previous-counter", ConnectionId = "jellyfin", ExternalItemId = "original", PlayCount = 2 });
        fixture.OverrideResponse = request => !InPhase(request.RequestUri!, phase) ? null :
            new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent("{\"error\":\"incompatible response\"}") };
        var sync = new SyncService(stored.Store, stored.Catalog, stored.Gate, [fixture.Connector], new(false), stored.SyncStatus, stored.History, NullLogger<SyncService>.Instance, FakeExceptionDiagnostics.Instance);

        await sync.RefreshAsync();

        Assert.AreEqual(original.Id, (await stored.Store.ReadAllAsync<SourceItem>()).Single().Id);
        Assert.AreEqual("previous-play", (await stored.Store.ReadAllAsync<PlayEvent>()).Single().Id);
        Assert.AreEqual(2, (await stored.Store.ReadAllAsync<UsageCounter>()).Single().PlayCount);
        Assert.AreEqual(connection.LastSuccessfulSync, (await stored.Store.ReadAsync<Connection>("jellyfin"))!.LastSuccessfulSync);
        Assert.AreEqual(SyncRunStatus.Failed, (await stored.Store.ReadAllAsync<SyncRun>()).Single().Status);
        Assert.IsFalse(sync.Running);
        Assert.AreEqual(0, fixture.ActiveRequests);
    }

    [DataTestMethod]
    [DataRow("counters")]
    [DataRow("history")]
    public async Task CancellationStopsParallelRequestsAndLeavesTheTypedClientReusable(string phase)
    {
        using var fixture = new JellyfinImportFixture();
        using var cancellation = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = 0;
        fixture.BeforeResponseAsync = async (request, ct) =>
        {
            if (!InPhase(request.RequestUri!, phase))
            {
                return;
            }

            if (Interlocked.Increment(ref entered) == 4)
            {
                started.TrySetResult();
            }

            await Task.Delay(Timeout.Infinite, ct);
        };
        var read = fixture.Connector.ReadAsync(fixture.Connection, null, cancellation.Token);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            try
            {
                await read;
                Assert.Fail("A cancelled import must not return a partial snapshot.");
            }
            catch (OperationCanceledException)
            {
            }
            Assert.AreEqual(0, fixture.ActiveRequests);
        }
        finally
        {
            cancellation.Cancel();
        }

        fixture.BeforeResponseAsync = null;
        var retried = await fixture.Connector.ReadAsync(fixture.Connection, null, default);
        Assert.AreEqual(5, retried.Items.Count);
        Assert.AreEqual(24, retried.Counters.Count);
        Assert.AreEqual(12, retried.Events.Count);
    }

    [TestMethod]
    public async Task FreshSeriesDeletionChecksStillFetchAllEpisodeFilesAndCurrentUserCounters()
    {
        using var fixture = new JellyfinImportFixture { Episodes = 1002, Users = 3 };
        var connection = fixture.Connection with
        {
            ImportPlaybackReporting = false
        };
        var snapshot = await fixture.Connector.ReadAsync(connection, null, default);
        var series = snapshot.Items.Single(item => item.ExternalId == "series0");
        fixture.ResetCounters = true;

        var verified = (await fixture.Connector.ReadForDeletionAsync(connection, series, default)).Items.ToArray();
        var usage = await fixture.Connector.ReadUsageForDeletionAsync(connection, series, verified, default);

        Assert.AreEqual(1003, verified.Length);
        Assert.AreEqual(1002, verified.Count(item => item.Kind == MediaKind.Episode && item.Files.Single().SizeBytes == 123456789));
        Assert.IsTrue(verified.Where(item => item.Kind == MediaKind.Episode).All(item => item.SeriesExternalId == "series0"));
        Assert.AreEqual(3006, usage.Counters.Count);
        Assert.IsTrue(usage.Counters.All(counter => counter.ExternalItemId.StartsWith("episode") && counter.PlayCount == 0));
        Assert.AreEqual(3006, usage.Counters.Select(counter => counter.Id).Distinct().Count());
    }

    [DataTestMethod]
    [DataRow("repeated")]
    [DataRow("incomplete")]
    [DataRow("malformed")]
    public async Task BrokenCounterPaginationCannotBecomeASuccessfulPartialSnapshot(string failure)
    {
        using var fixture = new JellyfinImportFixture { Episodes = 1002, Users = 2 };
        fixture.OverrideResponse = request =>
        {
            var query = QueryHelpers.ParseQuery(request.RequestUri!.Query);
            if (!InPhase(request.RequestUri, "counters") || query["userId"] != "user0" || query["startIndex"] != "1000")
            {
                return null;
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = failure switch
                {
                    "repeated" => JsonContent.Create(new { Items = new[] { new { Id = "movie0", Type = "Movie" } }, TotalRecordCount = 1004 }),
                    "incomplete" => JsonContent.Create(new { Items = Array.Empty<object>(), TotalRecordCount = 1004 }),
                    _ => JsonContent.Create(new { Error = "Missing Items" })
                }
            };
        };

        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Connector.ReadAsync(fixture.Connection, null, default));

        Assert.AreEqual(0, fixture.ActiveRequests);
    }

    private static bool InPhase(Uri uri, string phase) => phase == "history"
        ? uri.AbsolutePath.EndsWith("/GetItems")
        : uri.AbsolutePath.EndsWith("/Items") && QueryHelpers.ParseQuery(uri.Query).ContainsKey("userId");

    [TestMethod]
    public async Task MissingEpisodeCounterForTheVerifiedInventoryStopsDeletion()
    {
        using var fixture = new JellyfinImportFixture { Episodes = 2, Users = 2 };
        var connection = fixture.Connection with { ImportPlaybackReporting = false };
        var series = new SourceItem { ExternalId = "series0", Kind = MediaKind.Series };
        var inventory = new[] { series }.Concat(Enumerable.Range(0, 3).Select(index =>
            new SourceItem { ExternalId = "episode" + index, Kind = MediaKind.Episode, SeriesExternalId = "series0" })).ToArray();
        await Assert.ThrowsExceptionAsync<ReportingException>(() =>
            fixture.Connector.ReadUsageForDeletionAsync(connection, series, inventory, default));
    }
}
