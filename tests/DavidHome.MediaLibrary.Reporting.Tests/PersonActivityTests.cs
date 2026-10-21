using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class PersonActivityTests
{
    [DataTestMethod]
    [DataRow(null)]
    [DataRow(30)]
    [DataRow(1)]
    public void SourceContributionsMatchTheCombinedPeriodAndActivityIsPagedAfterSourcePrecedence(int? days)
    {
        var snapshot = AnalyticsScalabilityFixture.Create(3, 3);
        var service = new PersonActivityService(new());
        var report = service.Calculate(snapshot, "person-0", new(), AnalyticsScalabilityFixture.Now, days, int.MaxValue, 1);
        Assert.AreEqual(2, report.Sources.Length);
        Assert.AreEqual(report.Person.WatchHours ?? 0, report.Sources.Sum(source => source.WatchTime.Hours ?? 0), 0.0000001);
        Assert.AreEqual(report.Person.RecordedPlays, report.Sources.Sum(source => source.RecordedPlays));
        Assert.AreEqual(days == 1 ? 0 : 2, report.Activity.Total);
        Assert.AreEqual(days == 1 ? 1 : 2, report.Activity.Page);
        Assert.AreEqual(days == 1 ? 0 : 1, report.Activity.Items.Length);
        if (days != 1)
        {
            Assert.AreEqual(2d, report.Sources.Single(source => source.Provider == ProviderKind.Plex).WatchTime.EstimatedHours);
            Assert.AreEqual(300d / 3600, report.Sources.Single(source => source.Provider == ProviderKind.Jellyfin).WatchTime.ActivityEstimatedHours);
        }
    }

    [TestMethod]
    public void TautulliEnrichesPlexWithoutAddingTheSameNativeWatchAgain()
    {
        var snapshot = AnalyticsScalabilityFixture.Create(1, 1);
        var native = snapshot.Events.Single(play => play.ConnectionId == "plex");
        snapshot = snapshot with
        {
            Connections = [.. snapshot.Connections, new Connection { Id = "tautulli", Kind = ProviderKind.Tautulli, MediaServerConnectionId = "plex", DetailedHistoryFrom = AnalyticsScalabilityFixture.Now.AddDays(-10), LastSuccessfulSync = AnalyticsScalabilityFixture.Now }],
            Users = [.. snapshot.Users, new ExternalUser { Id = "tautulli-user", ConnectionId = "tautulli", ExternalId = "user-0", PersonId = "person-0" }],
            Events = [.. snapshot.Events, native with { Id = "measured", ConnectionId = "tautulli", ExternalEventId = "measured", Evidence = EvidenceKind.DetailedSession, ActiveSeconds = 600 }]
        };
        var report = new PersonActivityService(new()).Calculate(snapshot, "person-0", new(), AnalyticsScalabilityFixture.Now);
        Assert.AreEqual(2, report.Activity.Total);
        Assert.AreEqual(2, report.Person.RecordedPlays);
        Assert.AreEqual(900d / 3600, report.Person.WatchHours);
        var plex = report.Sources.Single(source => source.Provider == ProviderKind.Plex);
        Assert.AreEqual(600d / 3600, plex.WatchTime.KnownHours);
        CollectionAssert.AreEqual(new[] { ProviderKind.Tautulli }, plex.EvidenceProviders);
        Assert.AreEqual(1, plex.RecordedPlays);
    }

    [TestMethod]
    public void MissingDurationStaysUnknownAndMembershipsAndRequestsNeverBecomeWatches()
    {
        var snapshot = AnalyticsScalabilityFixture.Create(1, 1);
        snapshot.Connections[0].EstimateWatchTime = false;
        snapshot.Connections[1].EstimateWatchTime = false;
        snapshot = snapshot with
        {
            Connections = [.. snapshot.Connections, new Connection { Id = "seerr", Kind = ProviderKind.Seerr }, new Connection { Id = "wizarr", Kind = ProviderKind.Wizarr }],
            Users = [.. snapshot.Users, new ExternalUser { Id = "requester", ConnectionId = "seerr", ExternalId = "requester", PersonId = "person-0" }, new ExternalUser { Id = "member", ConnectionId = "wizarr", ExternalId = "member", PersonId = "person-0" }],
            Requests = [new MediaRequest { ConnectionId = "seerr", ExternalUserId = "requester" }]
        };
        var report = new PersonActivityService(new()).Calculate(snapshot, "person-0", new(), AnalyticsScalabilityFixture.Now);
        Assert.IsNull(report.Person.WatchHours);
        Assert.AreEqual(2, report.Activity.Total);
        Assert.AreEqual(1, report.RequestCounts["seerr"]);
        Assert.AreEqual(2, report.Sources.Length);
        Assert.IsTrue(report.Activity.Items.All(item => item.WatchTime.Hours is null));
    }
}
