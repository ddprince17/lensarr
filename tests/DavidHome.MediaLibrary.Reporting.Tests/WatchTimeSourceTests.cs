using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class WatchTimeSourceTests
{
    [DataTestMethod]
    [DataRow(null)]
    [DataRow(30)]
    [DataRow(1)]
    public void MediaServerContributionsMatchTheCombinedReportingWindow(int? days)
    {
        var snapshot = AnalyticsScalabilityFixture.Create(3, 3);
        var selected = AnalyticsService.SelectEvents(snapshot);
        var now = AnalyticsScalabilityFixture.Now;

        var combined = WatchTimeService.Calculate(snapshot, selected, now, days);
        var sources = WatchTimeService.Sources(snapshot, selected, new(), now, days);

        Assert.AreEqual(2, sources.Length);
        Assert.AreEqual(combined.Hours ?? 0, sources.Sum(source => source.WatchTime.Hours ?? 0), 0.000001);
        Assert.AreEqual(combined.EstimatedHours ?? 0, sources.Sum(source => source.WatchTime.EstimatedHours ?? 0), 0.000001);
        Assert.AreEqual(days == 1 ? 0 : 6, sources.Sum(source => source.RecordedPlays));
        Assert.IsTrue(sources.All(source => source.WatchTime.PlexAllTimeHours is null));
        if (days != 1)
        {
            Assert.IsTrue(sources.Single(source => source.Provider == ProviderKind.Jellyfin).WatchTime.Hours > 0,
                "Jellyfin's imported playback contributes hours without requiring a separate dashboard aggregate.");
        }
    }

    [TestMethod]
    public void DashboardReferencesRemainSeparateFromEstimatedContributions()
    {
        var snapshot = AnalyticsScalabilityFixture.Create(1, 1);
        snapshot.Connections[0].ServerIdentity = "pms";
        snapshot = snapshot with
        {
            WatchTimes = [new ServerWatchTime
            {
                ConnectionId = "plex",
                ServerIdentity = "pms",
                ObservedAt = AnalyticsScalabilityFixture.Now,
                Users = [new() { ExternalUserId = "user-0", MovieSeconds = 180000 }]
            }]
        };
        var selected = AnalyticsService.SelectEvents(snapshot);

        var sources = WatchTimeService.Sources(snapshot, selected, new(), AnalyticsScalabilityFixture.Now);

        var plex = sources.Single(source => source.Provider == ProviderKind.Plex);
        var jellyfin = sources.Single(source => source.Provider == ProviderKind.Jellyfin);
        Assert.AreEqual(2d, plex.WatchTime.Hours);
        Assert.AreEqual(50d, plex.WatchTime.PlexAllTimeHours);
        Assert.AreEqual(300d / 3600, jellyfin.WatchTime.Hours);
        Assert.IsNull(jellyfin.WatchTime.PlexAllTimeHours);
        Assert.AreEqual(WatchTimeService.Calculate(snapshot, selected, AnalyticsScalabilityFixture.Now).Hours ?? 0,
            sources.Sum(source => source.WatchTime.Hours ?? 0), 0.000001);
    }
}
