using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Integrations;
using DavidHome.MediaLibrary.Reporting.Models;
using Microsoft.AspNetCore.WebUtilities;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class JellyfinActivityTests
{
    private static readonly DateTimeOffset Started = DateTimeOffset.UtcNow.AddDays(-1);

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ShortPlaysUseTheirIntervalsWithoutAPluginAndNotFullRuntime(bool substringFilter)
    {
        using var fixture = new JellyfinImportFixture { Users = 1, ResetCounters = true };
        var entries = Enumerable.Range(0, 10).SelectMany(index => new[]
        {
            Entry(index * 2 + 1, "VideoPlayback", Started.AddMinutes(index * 10)),
            Entry(index * 2 + 2, "VideoPlaybackStopped", Started.AddMinutes(index * 10 + 1))
        }).ToArray();
        fixture.OverrideResponse = request => ActivityPage(request, entries, substringFilter);
        var snapshot = await fixture.Connector.ReadAsync(fixture.Connection with
        {
            ImportPlaybackReporting = false
        }, null, default);

        Assert.AreEqual(10, snapshot.Events.Count);
        Assert.AreEqual(600d, snapshot.Events.Sum(play => play.ActivityEstimatedSeconds));
        Assert.IsTrue(snapshot.Events.All(play => play.ActiveSeconds is null && play.ProgressPercent is null && play.Evidence == EvidenceKind.NativeHistory));
        Assert.AreEqual(1, snapshot.ActivityHistoryVersion);
        Assert.AreEqual(10, snapshot.Events.Select(play => play.Id).Distinct().Count());
        Assert.IsFalse(fixture.Requests.Any(uri => uri.AbsolutePath.Contains("user_usage_stats")));
        Assert.IsTrue(fixture.Requests.Where(uri => uri.AbsolutePath.EndsWith("/Entries")).All(uri =>
            !uri.Query.Contains("key", StringComparison.OrdinalIgnoreCase) && uri.Query.Contains("maxDate=")));
    }

    [DataTestMethod]
    [DataRow(300d, 300d)]
    [DataRow(0d, 0d)]
    [DataRow(7200d, 3600d)]
    [DataRow(43200d, 3600d)]
    [DataRow(43201d, null)]
    public async Task ElapsedTimeIsCappedAtRuntimeAndImplausibleGapsStayUnknown(double elapsed, double? expected)
    {
        using var fixture = new JellyfinImportFixture();
        fixture.OverrideResponse = request => ActivityPage(request,
            [Entry(1, "VideoPlayback", Started), Entry(2, "VideoPlaybackStopped", Started.AddSeconds(elapsed))]);
        var snapshot = await fixture.Connector.ReadAsync(fixture.Connection with
        {
            ImportPlaybackReporting = false
        }, null, default);
        Assert.AreEqual(expected, snapshot.Events.Single().ActivityEstimatedSeconds);
        Assert.IsNull(snapshot.Events.Single().ActiveSeconds);
    }

    [TestMethod]
    public async Task MissingAndConcurrentStartsStayUnknownUntilTheAmbiguousCohortEnds()
    {
        using var fixture = new JellyfinImportFixture();
        fixture.OverrideResponse = request => ActivityPage(request,
        [
            Entry(1, "VideoPlaybackStopped", Started.AddMinutes(-1)),
            Entry(2, "VideoPlayback", Started),
            Entry(3, "VideoPlayback", Started.AddMinutes(1)),
            Entry(4, "VideoPlaybackStopped", Started.AddMinutes(2)),
            Entry(5, "VideoPlaybackStopped", Started.AddMinutes(3)),
            Entry(6, "VideoPlayback", Started.AddHours(1)),
            Entry(7, "VideoPlaybackStopped", Started.AddHours(1).AddMinutes(5)),
            Entry(8, "VideoPlayback", Started.AddHours(2))
        ]);
        var snapshot = await fixture.Connector.ReadAsync(fixture.Connection with
        {
            ImportPlaybackReporting = false
        }, null, default);
        Assert.AreEqual(4, snapshot.Events.Count);
        Assert.AreEqual(1, snapshot.Events.Count(play => play.ActivityEstimatedSeconds.HasValue));
        Assert.AreEqual(300d, snapshot.Events.Sum(play => play.ActivityEstimatedSeconds));
        StringAssert.Contains(snapshot.Warnings.Single(warning => warning.StartsWith("Native playback activity:")), "3 with unknown duration");
    }

    [TestMethod]
    public async Task ClientConnectionEventsAndWatchedFlagsDoNotSupplyPlaybackTimes()
    {
        using var fixture = new JellyfinImportFixture();
        fixture.OverrideResponse = request => ActivityPage(request,
        [
            Entry(1, "SessionStarted", Started.AddHours(-2), item: null),
            Entry(2, "VideoPlayback", Started),
            Entry(3, "VideoPlaybackStopped", Started.AddMinutes(5)),
            Entry(4, "SessionEnded", Started.AddHours(2), item: null),
            Entry(5, "UserDataSaved", Started.AddMinutes(6))
        ], ignoreFilters: true);
        var snapshot = await fixture.Connector.ReadAsync(fixture.Connection with
        {
            ImportPlaybackReporting = false
        }, null, default);
        Assert.AreEqual(1, snapshot.Events.Count);
        Assert.AreEqual(300d, snapshot.Events.Single().ActivityEstimatedSeconds);
    }

    [TestMethod]
    public async Task ItemAndUserIdentitiesMustBothMatchAndUnknownCatalogTypesAreExcluded()
    {
        using var fixture = new JellyfinImportFixture();
        fixture.OverrideResponse = request => ActivityPage(request,
        [
            Entry(1, "VideoPlayback", Started),
            Entry(2, "VideoPlaybackStopped", Started.AddMinutes(1), user: "user1"),
            Entry(3, "VideoPlaybackStopped", Started.AddMinutes(2), item: "movie1"),
            Entry(4, "VideoPlaybackStopped", Started.AddMinutes(5)),
            Entry(5, "VideoPlayback", Started.AddHours(1), item: "series0"),
            Entry(6, "VideoPlaybackStopped", Started.AddHours(2), item: "series0"),
            Entry(7, "VideoPlayback", Started.AddHours(1), item: "deleted"),
            Entry(8, "VideoPlaybackStopped", Started.AddHours(2), item: "deleted"),
            Entry(9, "VideoPlayback", Started.AddHours(1), user: null)
        ]);
        var snapshot = await fixture.Connector.ReadAsync(fixture.Connection with
        {
            ImportPlaybackReporting = false
        }, null, default);
        Assert.AreEqual(1, snapshot.Events.Count);
        Assert.AreEqual(300d, snapshot.Events.Single().ActivityEstimatedSeconds);
    }

    [TestMethod]
    public async Task InitialNativeBackfillIsIndependentOfAnExistingPluginCheckpoint()
    {
        using var fixture = new JellyfinImportFixture();
        var old = Started.AddYears(-2);
        fixture.OverrideResponse = request => ActivityPage(request,
            [Entry(1, "VideoPlayback", old), Entry(2, "VideoPlaybackStopped", old.AddMinutes(5))]);
        var connection = fixture.Connection with
        {
            ImportPlaybackReporting = false,
            PlaybackHistoryVersion = 1,
            LastSuccessfulSync = DateTimeOffset.UtcNow
        };
        var first = await fixture.Connector.ReadAsync(connection, Started, default);
        Assert.AreEqual(old, first.Events.Single().StartedAt);
        var second = await fixture.Connector.ReadAsync(connection with
        {
            ActivityHistoryVersion = first.ActivityHistoryVersion!.Value
        }, Started, default);
        Assert.AreEqual(0, second.Events.Count);
        var requests = fixture.Requests.Where(uri => uri.AbsolutePath.EndsWith("/Entries")).ToArray();
        var lastFrom = DateTimeOffset.Parse(QueryHelpers.ParseQuery(requests[^1].Query)["minDate"].ToString(), CultureInfo.InvariantCulture);
        Assert.AreEqual(Started.AddHours(-12), lastFrom, "Incremental queries overlap by the maximum pairing interval.");
    }

    [TestMethod]
    public async Task AStopArrivingOnALaterSyncCompletesTheSameStablePlaybackWithoutDuplicates()
    {
        await using var stored = new TestFixture();
        using var fixture = new JellyfinImportFixture();
        await stored.InitializeAsync();
        await stored.Store.WriteAsync(fixture.Connection with
        {
            ImportPlaybackReporting = false,
            EstimateWatchTime = true
        });
        var entries = new List<JsonElement> { Entry(1, "VideoPlayback", Started) };
        fixture.OverrideResponse = request => ActivityPage(request, entries);
        var sync = new SyncService(stored.Store, stored.Catalog, stored.Gate, [fixture.Connector], new(false), stored.SyncStatus, stored.History, NullLogger<SyncService>.Instance, FakeExceptionDiagnostics.Instance);
        await sync.RefreshAsync();
        var before = (await stored.Store.ReadAllAsync<PlayEvent>()).Single();
        Assert.IsNull(before.ActivityEstimatedSeconds);
        entries.Add(Entry(2, "VideoPlaybackStopped", Started.AddMinutes(5)));
        await sync.RefreshAsync();
        await sync.RefreshAsync();
        var after = (await stored.Store.ReadAllAsync<PlayEvent>()).Single();
        Assert.AreEqual(before.Id, after.Id);
        Assert.AreEqual(300d, after.ActivityEstimatedSeconds);
        Assert.AreEqual(1, (await stored.Store.ReadAsync<Connection>("jellyfin"))!.ActivityHistoryVersion);
        var snapshot = await stored.Catalog.ReadAsync();
        Assert.AreEqual(300d / 3600, WatchTimeService.Calculate(snapshot, AnalyticsService.SelectEvents(snapshot), stored.Now).Hours);
    }

    [DataTestMethod]
    [DataRow(403, true)]
    [DataRow(404, true)]
    [DataRow(401, false)]
    [DataRow(500, false)]
    public async Task OnlyKnownOptionalCapabilityFailuresPermitAnImportWithoutActivity(int status, bool optional)
    {
        using var fixture = new JellyfinImportFixture();
        fixture.OverrideResponse = request => request.RequestUri!.AbsolutePath.EndsWith("/Entries")
            ? new HttpResponseMessage((HttpStatusCode)status) : null;
        var read = fixture.Connector.ReadAsync(fixture.Connection with
        {
            ImportPlaybackReporting = false
        }, null, default);
        if (!optional)
        {
            await Assert.ThrowsExceptionAsync<PlatformResponseException>(() => read);
            return;
        }
        var snapshot = await read;
        Assert.IsNull(snapshot.ActivityHistoryVersion);
        Assert.AreEqual(0, snapshot.Events.Count);
        Assert.IsTrue(snapshot.Warnings.Any(warning => warning.Contains("activity-log access")));
        Assert.AreEqual(5, snapshot.Items.Count);
    }

    [DataTestMethod]
    [DataRow("{\"Items\":null}")]
    [DataRow("{\"Items\":[],\"TotalRecordCount\":10}")]
    [DataRow("{\"Items\":[{\"Id\":1,\"Type\":\"VideoPlayback\"}]}")]
    [DataRow("{\"Items\":[null]}")]
    public async Task MalformedOrIncompleteActivityCannotAdvanceTheCheckpointOrReplaceSavedData(string json)
    {
        await using var stored = new TestFixture();
        using var fixture = new JellyfinImportFixture();
        await stored.InitializeAsync();
        var original = stored.Movie("jellyfin", "original");
        await stored.SeedAsync(original);
        var connection = fixture.Connection with
        {
            ImportPlaybackReporting = false,
            LastSuccessfulSync = Started
        };
        await stored.Store.WriteAsync(connection);
        fixture.OverrideResponse = request => request.RequestUri!.AbsolutePath.EndsWith("/Entries")
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) } : null;
        var sync = new SyncService(stored.Store, stored.Catalog, stored.Gate, [fixture.Connector], new(false), stored.SyncStatus, stored.History, NullLogger<SyncService>.Instance, FakeExceptionDiagnostics.Instance);
        await sync.RefreshAsync();
        Assert.AreEqual(original.Id, (await stored.Store.ReadAllAsync<SourceItem>()).Single().Id);
        Assert.AreEqual(0, (await stored.Store.ReadAllAsync<PlayEvent>()).Length);
        Assert.AreEqual(0, (await stored.Store.ReadAsync<Connection>("jellyfin"))!.ActivityHistoryVersion);
        Assert.AreEqual(connection.LastSuccessfulSync, (await stored.Store.ReadAsync<Connection>("jellyfin"))!.LastSuccessfulSync);
        Assert.AreEqual(SyncRunStatus.Failed, (await stored.Store.ReadAllAsync<SyncRun>()).Single().Status);
    }

    [TestMethod]
    public async Task RepeatedActivityPagesFailRatherThanInflatingPlaysOrLoopingForever()
    {
        using var fixture = new JellyfinImportFixture();
        fixture.OverrideResponse = request => request.RequestUri!.AbsolutePath.EndsWith("/Entries")
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { Items = new[] { Entry(1, "VideoPlayback", Started) }, TotalRecordCount = 5 }) } : null;
        var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Connector.ReadAsync(fixture.Connection with { ImportPlaybackReporting = false }, null, default));
        StringAssert.Contains(error.Message, "repeated");
    }

    [TestMethod]
    public async Task ServersWithoutPageTotalsContinueUntilAnEmptyPage()
    {
        using var fixture = new JellyfinImportFixture();
        var entries = Enumerable.Range(0, 3).SelectMany(index => new[]
        {
            Entry(index * 2 + 1, "VideoPlayback", Started.AddMinutes(index * 10)),
            Entry(index * 2 + 2, "VideoPlaybackStopped", Started.AddMinutes(index * 10 + 1))
        });
        fixture.OverrideResponse = request => ActivityPage(request, entries, omitTotals: true);
        var snapshot = await fixture.Connector.ReadAsync(fixture.Connection with
        {
            ImportPlaybackReporting = false
        }, null, default);
        Assert.AreEqual(3, snapshot.Events.Count);
        Assert.AreEqual(180d, snapshot.Events.Sum(play => play.ActivityEstimatedSeconds));
        Assert.AreEqual(7, fixture.Requests.Count(uri => uri.AbsolutePath.EndsWith("/Entries")));
    }

    [TestMethod]
    public async Task MatchedActivityCanEstimateWithoutARuntimeButNeverUsesASeriesRuntime()
    {
        using var fixture = new JellyfinImportFixture();
        fixture.OverrideResponse = request => ActivityPage(request,
            [Entry(1, "VideoPlayback", Started), Entry(2, "VideoPlaybackStopped", Started.AddMinutes(5))]) ??
            (request.RequestUri!.AbsolutePath.EndsWith("/Items") && !QueryHelpers.ParseQuery(request.RequestUri.Query).ContainsKey("userId")
                ? new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new
                    {
                        Items = new[] { new { Id = "movie0", Type = "Movie", Name = "Unknown runtime" } },
                        TotalRecordCount = 1
                    })
                } : null);
        var snapshot = await fixture.Connector.ReadAsync(fixture.Connection with
        {
            ImportPlaybackReporting = false
        }, null, default);
        Assert.IsNull(snapshot.Events.Single().RuntimeSeconds);
        Assert.AreEqual(300d, snapshot.Events.Single().ActivityEstimatedSeconds);
    }

    [TestMethod]
    public async Task ActivityCancellationAbortsBothRequestsAndLeavesTheClientReusable()
    {
        using var fixture = new JellyfinImportFixture();
        using var cancellation = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = 0;
        fixture.BeforeResponseAsync = async (request, ct) =>
        {
            if (!request.RequestUri!.AbsolutePath.EndsWith("/Entries"))
            {
                return;
            }

            if (Interlocked.Increment(ref active) == 2)
            {
                started.TrySetResult();
            }

            await Task.Delay(Timeout.Infinite, ct);
        };
        var connection = fixture.Connection with
        {
            ImportPlaybackReporting = false
        };
        var read = fixture.Connector.ReadAsync(connection, null, cancellation.Token);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            try
            {
                await read;
                Assert.Fail("A cancelled activity import must not return a partial snapshot.");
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
        Assert.AreEqual(1, (await fixture.Connector.ReadAsync(connection, null, default)).ActivityHistoryVersion);
    }

    private static JsonElement Entry(long id, string type, DateTimeOffset date, string? user = "user0", string? item = "movie0") =>
        JsonSerializer.SerializeToElement(new
        {
            Id = id,
            Type = type,
            Date = date,
            UserId = user,
            ItemId = item,
            Name = "Localized human text must not be parsed as a device or session identifier"
        });

    private static HttpResponseMessage? ActivityPage(HttpRequestMessage request, IEnumerable<JsonElement> entries,
        bool substring = true, bool ignoreFilters = false, bool omitTotals = false)
    {
        if (!request.RequestUri!.AbsolutePath.EndsWith("/Entries"))
        {
            return null;
        }

        var query = QueryHelpers.ParseQuery(request.RequestUri.Query);
        var type = query["type"].ToString();
        var from = DateTimeOffset.Parse(query["minDate"].ToString(), CultureInfo.InvariantCulture);
        var until = DateTimeOffset.Parse(query["maxDate"].ToString(), CultureInfo.InvariantCulture);
        var rows = entries.Where(entry => ignoreFilters || (substring ? entry.GetProperty("Type").GetString()!.Contains(type) : entry.GetProperty("Type").GetString() == type))
            .Where(entry => ignoreFilters || entry.GetProperty("Date").GetDateTimeOffset() >= from && entry.GetProperty("Date").GetDateTimeOffset() <= until)
            .OrderBy(entry => entry.GetProperty("Date").GetDateTimeOffset()).ThenBy(entry => entry.GetProperty("Id").GetInt64()).ToArray();
        var offset = int.Parse(query["startIndex"].ToString(), CultureInfo.InvariantCulture);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { Items = rows.Skip(offset).Take(2), TotalRecordCount = omitTotals ? (int?)null : rows.Length }) };
    }
}
