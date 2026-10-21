using System.Globalization;
using System.Net;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class JellyfinPlaybackHistoryTests
{
    [DataTestMethod]
    [DataRow("10:16 PM", "2020-01-02T22:16:00Z")]
    [DataRow("12:34 AM", "2020-01-02T00:34:00Z")]
    [DataRow("12:00 PM", "2020-01-02T12:00:00Z")]
    [DataRow("1:06 AM", "2020-01-02T01:06:00Z")]
    [DataRow("11:55 PM", "2020-01-02T23:55:00Z")]
    [DataRow(" 6:45 pm ", "2020-01-02T18:45:00Z")]
    [DataRow("18:45:00", "2020-01-02T18:45:00Z")]
    [DataRow("18:45:00.1234567", "2020-01-02T18:45:00.1234567Z")]
    [DataRow("2020-01-02T22:16:45Z", "2020-01-02T22:16:45Z")]
    [DataRow("2020-01-02T22:16:45-04:00", "2020-01-03T02:16:45Z")]
    public async Task HistoryUsesTheRequestedDayForClockTimesAndHonorsCompleteTimestamps(string time, string expected)
    {
        using var fixture = new JellyfinImportFixture { HistoryTime = time, Users = 1 };
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-CA");
            var snapshot = await fixture.Connector.ReadAsync(fixture.Connection, null, default);
            var play = snapshot.Events.Single(play => play.ExternalEventId == "plugin:user0:2020-01-02");

            Assert.AreEqual(DateTimeOffset.Parse(expected, CultureInfo.InvariantCulture), play.StartedAt);
            Assert.AreEqual(TimeSpan.Zero, play.StartedAt.Offset);
            Assert.AreEqual(3600d, play.ActiveSeconds);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [DataTestMethod]
    [DataRow("")]
    [DataRow("yesterday")]
    [DataRow("25:99 PM")]
    [DataRow("2020-99-99T25:99:00Z")]
    public async Task InvalidHistoryTimesCannotBeSilentlyReplacedWithTodaysDate(string time)
    {
        using var fixture = new JellyfinImportFixture { HistoryTime = time, Users = 1 };

        var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Connector.ReadAsync(fixture.Connection, null, default));

        Assert.IsTrue(error.Message.Contains("timestamp"));
        Assert.AreEqual(502, error.StatusCode);
    }

    [TestMethod]
    public async Task CorrectedImportBackfillsOnceRepairsExistingRowsAndFeedsAnalyticsWithoutDuplicatingCounters()
    {
        await using var stored = new TestFixture();
        using var fixture = new JellyfinImportFixture { HistoryTime = "10:16 PM" };
        await stored.InitializeAsync();
        var legacy = fixture.Connection with
        {
            LastSuccessfulSync = stored.Now,
            DetailedHistoryFrom = stored.Now.AddYears(-10)
        };
        await stored.Store.WriteAsync(legacy);
        // An old timestamp with a stable plugin row ID must be replaced during the corrective import.
        var oldId = Identity.For("jellyfin", "plugin", "user0:2020-01-02");
        await stored.Store.WriteAsync(new PlayEvent
        {
            Id = oldId,
            ConnectionId = "jellyfin",
            MediaServerConnectionId = "jellyfin",
            ExternalItemId = "movie0",
            ExternalUserId = "user0",
            ExternalEventId = "plugin:user0:2020-01-02",
            StartedAt = stored.Now,
            ActiveSeconds = 3600,
            Evidence = EvidenceKind.DetailedSession
        });
        var sync = new SyncService(stored.Store, stored.Catalog, stored.Gate, [fixture.Connector], new(false), stored.SyncStatus, stored.History, NullLogger<SyncService>.Instance, FakeExceptionDiagnostics.Instance);

        await sync.RefreshAsync();
        var repaired = await stored.Store.ReadAsync<Connection>("jellyfin");
        Assert.AreEqual(1, repaired!.PlaybackHistoryVersion);
        Assert.AreEqual(new DateTimeOffset(2020, 1, 2, 22, 16, 0, TimeSpan.Zero), (await stored.Store.ReadAsync<PlayEvent>(oldId))!.StartedAt);
        await sync.RefreshAsync();

        var snapshot = await stored.Catalog.ReadAsync();
        var selected = AnalyticsService.SelectEvents(snapshot);
        var titles = stored.Analytics.Titles(snapshot, new(), stored.Now);
        var people = stored.Analytics.People(snapshot, new(), stored.Now);
        Assert.AreEqual(12, selected.Length);
        Assert.AreEqual(12, titles.Sum(title => title.RecordedPlays));
        Assert.AreEqual(12d, WatchTimeService.Calculate(snapshot, selected, stored.Now).Hours);
        Assert.AreEqual(12, people.Sum(person => person.RecordedPlays));
        Assert.AreEqual(12, titles.Sum(title => title.ProviderPlayCount));
        Assert.AreEqual(6, selected.Count(play => play.StartedAt.Year == 2020));
        Assert.AreEqual(6, stored.Analytics.Titles(snapshot, new(), stored.Now, 30).Sum(title => title.RecordedPlays));
        Assert.IsTrue(snapshot.Events.Select(play => play.Id).Distinct().Count() == snapshot.Events.Length);
        var activity = fixture.Requests.Where(uri => uri.AbsolutePath.EndsWith("/PlayActivity")).ToArray();
        Assert.IsTrue(activity[0].Query.Contains("days=3652"));
        Assert.IsTrue(activity[1].Query.Contains("days=4"));
        Assert.IsTrue(fixture.Requests.Where(uri => uri.AbsolutePath.EndsWith("/PlayActivity") || uri.AbsolutePath.EndsWith("/GetItems"))
            .All(uri => uri.Query.Contains("filter=Movie,Episode") && uri.Query.Contains("timezoneOffset=0")));
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MissingOrDisabledPluginDoesNotCompleteTheCorrectiveBackfill(bool disabled)
    {
        await using var stored = new TestFixture();
        using var fixture = new JellyfinImportFixture();
        await stored.InitializeAsync();
        await stored.Store.WriteAsync(fixture.Connection with
        {
            LastSuccessfulSync = stored.Now,
            ImportPlaybackReporting = !disabled
        });
        if (!disabled)
        {
            fixture.OverrideResponse = request => request.RequestUri!.AbsolutePath.EndsWith("/PlayActivity")
                ? new HttpResponseMessage(HttpStatusCode.NotFound) : null;
        }
        var sync = new SyncService(stored.Store, stored.Catalog, stored.Gate, [fixture.Connector], new(false), stored.SyncStatus, stored.History, NullLogger<SyncService>.Instance, FakeExceptionDiagnostics.Instance);

        await sync.RefreshAsync();
        var pending = (await stored.Store.ReadAsync<Connection>("jellyfin"))!;
        Assert.AreEqual(0, pending.PlaybackHistoryVersion);
        Assert.AreEqual(0, (await stored.Store.ReadAllAsync<PlayEvent>()).Length);
        fixture.OverrideResponse = null;
        await stored.Store.WriteAsync(pending with
        {
            ImportPlaybackReporting = true
        });
        await sync.RefreshAsync();

        Assert.AreEqual(1, (await stored.Store.ReadAsync<Connection>("jellyfin"))!.PlaybackHistoryVersion);
        Assert.AreEqual(12, (await stored.Store.ReadAllAsync<PlayEvent>()).Length);
        Assert.IsTrue(fixture.Requests.Last(uri => uri.AbsolutePath.EndsWith("/PlayActivity")).Query.Contains("days=3652"));
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task FailedHistoryOrPersistenceCannotAdvanceTheSavedImportRevision(bool storageFailure)
    {
        await using var stored = new TestFixture();
        using var fixture = new JellyfinImportFixture();
        await stored.InitializeAsync();
        await stored.Store.WriteAsync(fixture.Connection with
        {
            LastSuccessfulSync = stored.Now
        });
        if (!storageFailure)
        {
            fixture.OverrideResponse = request => request.RequestUri!.AbsolutePath.EndsWith("/GetItems")
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : null;
        }
        var store = new FaultingReportingStore(stored.Store) { CommitFailure = storageFailure ? new IOException("storage unavailable") : null };
        var sync = new SyncService(store, stored.Catalog, stored.Gate, [fixture.Connector], new(false), stored.SyncStatus, stored.History, NullLogger<SyncService>.Instance, FakeExceptionDiagnostics.Instance);

        if (storageFailure)
        {
            await Assert.ThrowsExceptionAsync<IOException>(() => sync.RefreshAsync());
        }
        else
        {
            await sync.RefreshAsync();
        }

        Assert.AreEqual(0, (await stored.Store.ReadAsync<Connection>("jellyfin"))!.PlaybackHistoryVersion);
        Assert.AreEqual(0, (await stored.Store.ReadAllAsync<PlayEvent>()).Length);
        Assert.AreEqual(0, (await stored.Store.ReadAsync<Connection>("jellyfin"))!.ActivityHistoryVersion);
        Assert.AreEqual(stored.Now, (await stored.Store.ReadAsync<Connection>("jellyfin"))!.LastSuccessfulSync);
    }
}
