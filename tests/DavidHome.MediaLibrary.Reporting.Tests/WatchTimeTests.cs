using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class WatchTimeTests
{
    [TestMethod]
    public void PlexTotalsReplaceTautulliAndObservedHoursOnTheSameServer()
    {
        var snapshot = Snapshot();
        var events = AnalyticsService.SelectEvents(snapshot);
        var time = WatchTimeService.Calculate(snapshot, events, DateTimeOffset.UtcNow, personId: "person");

        Assert.AreEqual(2, events.Length, "Tautulli replaces the overlapping native and observed session.");
        Assert.AreEqual(3.5d, time.Hours, "Three Plex hours and half an hour on Jellyfin; do not add the Plex/Tautulli hour twice.");
        Assert.AreEqual(3d, time.PlexAllTimeHours);
        Assert.AreEqual(1d, time.PlexAllTimeMovieHours);
        Assert.AreEqual(2d, time.PlexAllTimeSeriesHours);
        Assert.AreEqual("Plex server totals and measured sessions on other servers", time.Source);
    }

    [TestMethod]
    public void AllTimeServerTotalsCannotBecomeRollingOrLibraryFilteredHours()
    {
        var snapshot = Snapshot();
        var events = AnalyticsService.SelectEvents(snapshot);
        var recent = WatchTimeService.Calculate(snapshot, events, DateTimeOffset.UtcNow, 30);
        Assert.AreEqual(1.5d, recent.Hours);
        Assert.AreEqual(3d, recent.PlexAllTimeHours, "Separately labeled server totals can still be shown alongside a recent-period view.");
        var restricted = snapshot with
        {
            Connections =
            [.. snapshot.Connections.Select(connection => connection.Id == "plex" ? connection with { LibraryIds = ["movies"] } : connection)]
        };
        var filtered = WatchTimeService.Calculate(restricted, events, DateTimeOffset.UtcNow);
        Assert.AreEqual(1.5d, filtered.Hours);
        Assert.AreEqual("Measured sessions", filtered.Source);
        Assert.AreEqual(3d, filtered.PlexAllTimeHours);
        var otherLibrary = snapshot with
        {
            Connections =
            [.. snapshot.Connections.Select(connection => connection.Id == "plex" ? connection with { LibraryIds = ["another-library"] } : connection)]
        };
        Assert.AreEqual(0.5d, WatchTimeService.Calculate(otherLibrary, events, DateTimeOffset.UtcNow).Hours,
            "A selected library cannot receive measured hours from another Plex library.");
    }

    [TestMethod]
    public void DisabledOrReplacedServersCannotSupplyDurationAndDuplicateSnapshotsAreNotAdded()
    {
        var snapshot = Snapshot();
        var old = snapshot.WatchTimes.Single() with
        {
            Id = "old",
            ObservedAt = DateTimeOffset.UtcNow.AddYears(-1),
            Users = [new() { ExternalUserId = "1", MovieSeconds = 999999 }]
        };
        var duplicate = snapshot with
        {
            WatchTimes = [old, .. snapshot.WatchTimes]
        };
        Assert.AreEqual(3.5d, WatchTimeService.Calculate(duplicate, AnalyticsService.SelectEvents(duplicate), DateTimeOffset.UtcNow).Hours);

        foreach (var connection in new[] { snapshot.Connections[0] with { Enabled = false }, snapshot.Connections[0] with { ServerIdentity = "replacement" } })
        {
            var changed = snapshot with
            {
                Connections = [connection, .. snapshot.Connections.Skip(1)]
            };
            Assert.IsNull(WatchTimeService.Calculate(changed, AnalyticsService.SelectEvents(changed), DateTimeOffset.UtcNow).PlexAllTimeHours);
        }
    }

    [TestMethod]
    public void PersonRestrictionAndVerifiedCloudOwnerAliasApplyToServerTotals()
    {
        var snapshot = Snapshot();
        var totals = snapshot.WatchTimes.Single() with
        {
            Users = [new() { ExternalUserId = "100", MovieSeconds = 3600 }, new() { ExternalUserId = "42", SeriesSeconds = 7200 }]
        };
        snapshot = snapshot with
        {
            WatchTimes = [totals],
            Users = [.. snapshot.Users, new() { Id = "other", ConnectionId = "plex", ExternalId = "42", PersonId = "another" }]
        };
        var events = AnalyticsService.SelectEvents(snapshot);
        var owner = WatchTimeService.Calculate(snapshot, events, DateTimeOffset.UtcNow, personId: "person");
        Assert.AreEqual(1d, owner.PlexAllTimeHours);
        Assert.AreEqual(1.5d, owner.Hours);
        var other = WatchTimeService.Calculate(snapshot, events, DateTimeOffset.UtcNow, personId: "another");
        Assert.AreEqual(2d, other.Hours);
        Assert.IsNull(WatchTimeService.Calculate(snapshot, events, DateTimeOffset.UtcNow, personId: "unknown").Hours);
    }

    private static LibrarySnapshot Snapshot()
    {
        var now = DateTimeOffset.UtcNow;
        var plex = new Connection { Id = "plex", Kind = ProviderKind.Plex, ServerIdentity = "pms", LastSuccessfulSync = now };
        var tautulli = new Connection { Id = "tautulli", Kind = ProviderKind.Tautulli, MediaServerConnectionId = "plex", DetailedHistoryFrom = now.AddYears(-1), LastSuccessfulSync = now };
        var jellyfin = new Connection { Id = "jellyfin", Kind = ProviderKind.Jellyfin, LastSuccessfulSync = now };
        var play = new PlayEvent { Id = "rich", ConnectionId = "tautulli", MediaServerConnectionId = "plex", ExternalUserId = "t1", ExternalItemId = "movie", ExternalEventId = "rich", StartedAt = now.AddDays(-1), ActiveSeconds = 3600, Evidence = EvidenceKind.DetailedSession };
        return new LibrarySnapshot([plex, tautulli, jellyfin], [new() { Id = Identity.For("plex", "movie"), ConnectionId = "plex", ExternalId = "movie", LibraryId = "movies" }], [],
            [new() { Id = "p", ConnectionId = "plex", ExternalId = "1", ProviderAccountId = "100", PersonId = "person" },
                new() { Id = "t", ConnectionId = "tautulli", ExternalId = "t1", PersonId = "person" },
                new() { Id = "j", ConnectionId = "jellyfin", ExternalId = "j1", PersonId = "person" }],
            [new() { Id = "person", Name = "Viewer" }],
            [play,
                play with { Id = "observed", ConnectionId = "plex", ExternalUserId = "1", Evidence = EvidenceKind.ObservedSession },
                play with { Id = "native", ConnectionId = "plex", ExternalUserId = "1", ActiveSeconds = null, Evidence = EvidenceKind.NativeHistory },
                play with { Id = "jf", ConnectionId = "jellyfin", MediaServerConnectionId = "jellyfin", ExternalUserId = "j1", ActiveSeconds = 1800 }], [], [], [], [])
        {
            WatchTimes = [new() { Id = "stats", ConnectionId = "plex", ServerIdentity = "pms", ObservedAt = now,
                Users = [new() { ExternalUserId = "1", MovieSeconds = 3600, SeriesSeconds = 7200 }] }]
        };
    }
}
