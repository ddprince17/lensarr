using System.Text.Json;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class AnalyticsScalabilityTests
{
    [TestMethod]
    public void PeopleWithManyUnplayedCountersUseBoundedAllocationsAndRetainIndependentServerEvidence()
    {
        var snapshot = AnalyticsScalabilityFixture.Create();
        var analytics = new AnalyticsService();
        analytics.People(AnalyticsScalabilityFixture.Create(1, 1), new(), AnalyticsScalabilityFixture.Now);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var result = analytics.People(snapshot, new(), AnalyticsScalabilityFixture.Now);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.AreEqual(140, result.Length);
        Assert.AreEqual(280, result.Sum(person => person.RecordedPlays));
        Assert.AreEqual(280, result.Sum(person => person.ProviderPlayCount));
        Assert.AreEqual(0, result.Sum(person => person.Plays));
        Assert.AreEqual(140 * (2 + 300d / 3600), result.Sum(person => person.WatchHours)!.Value, 0.0000001);
        Assert.IsTrue(result.All(person => person.WatchTime.EstimatedPlays == 2));
        Assert.IsTrue(allocated < 64L * 1024 * 1024, $"People allocated {allocated / 1024 / 1024} MiB; counters must be indexed once, not per person.");
    }

    [TestMethod]
    public void ATitleViewerReportDoesNotCalculateTheWholeLibraryForEveryPerson()
    {
        var snapshot = AnalyticsScalabilityFixture.Create();
        var analytics = new AnalyticsService();
        analytics.Viewers(AnalyticsScalabilityFixture.Create(1, 1), "title-0", new(), AnalyticsScalabilityFixture.Now);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var result = analytics.Viewers(snapshot, "title-0", new(), AnalyticsScalabilityFixture.Now);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.AreEqual(1, result.Length);
        Assert.AreEqual("person-0", result[0].Id);
        Assert.AreEqual(2, result[0].RecordedPlays);
        Assert.AreEqual(2, result[0].ProviderPlayCount);
        Assert.AreEqual(2 + 300d / 3600, result[0].WatchHours);
        Assert.IsTrue(allocated < 64L * 1024 * 1024, $"Title viewers allocated {allocated / 1024 / 1024} MiB; unrelated titles must not be projected for every person.");
    }

    [DataTestMethod]
    [DataRow(null)]
    [DataRow(30)]
    [DataRow(1)]
    public void TitleViewerProjectionsMatchScopedLibraryMetricsIncludingMergedAccountsAndOwnerAliases(int? days)
    {
        var snapshot = AnalyticsScalabilityFixture.Create(4, 6);
        snapshot.People[1].MergedIntoId = snapshot.People[0].Id;
        var owner = snapshot.Users.First(user => user.ConnectionId == "plex" && user.ExternalId == "user-0");
        owner.ProviderAccountId = "cloud-owner";
        var play = snapshot.Events.First(play => play.ConnectionId == "plex" && play.ExternalUserId == owner.ExternalId);
        play.ExternalUserId = "cloud-owner";
        var analytics = new AnalyticsService();
        foreach (var title in snapshot.Titles)
        {
            var actual = analytics.Viewers(snapshot, title.Key, new(), AnalyticsScalabilityFixture.Now, days).ToDictionary(viewer => viewer.Id);
            foreach (var person in snapshot.People.Where(person => person.MergedIntoId is null))
            {
                var expected = analytics.Titles(snapshot, new(), AnalyticsScalabilityFixture.Now, days, person.Id).Single(metric => metric.Item.Key == title.Key);
                var visible = expected.Plays > 0 || expected.NativeHistoryPlays > 0 || expected.ProviderPlayCount > 0 || expected.LastPlayedAt.HasValue;
                Assert.AreEqual(visible, actual.ContainsKey(person.Id));
                if (!visible)
                {
                    continue;
                }

                var viewer = actual[person.Id];
                Assert.AreEqual(expected.RecordedPlays, viewer.RecordedPlays);
                Assert.AreEqual(expected.Plays, viewer.Plays);
                Assert.AreEqual(expected.NativeHistoryPlays, viewer.NativeHistoryPlays);
                Assert.AreEqual(expected.ProviderPlayCount, viewer.ProviderPlayCount);
                Assert.AreEqual(expected.LastPlayedAt, viewer.LastPlayedAt);
                Assert.AreEqual(JsonSerializer.Serialize(expected.WatchTime, ModelJson.Options), JsonSerializer.Serialize(viewer.WatchTime, ModelJson.Options));
            }
        }
    }

    [TestMethod]
    public void IndexesAreRebuiltForChangedEvidenceAndConnectionSettings()
    {
        var snapshot = AnalyticsScalabilityFixture.Create(1, 1);
        var analytics = new AnalyticsService();
        Assert.AreEqual(2, analytics.People(snapshot, new(), AnalyticsScalabilityFixture.Now).Single().WatchTime.EstimatedPlays);
        snapshot.Connections[0].Enabled = false;
        Assert.AreEqual(1, analytics.People(snapshot, new(), AnalyticsScalabilityFixture.Now).Single().WatchTime.EstimatedPlays);
        snapshot.Events[1].ActiveSeconds = 60;
        var changed = analytics.People(snapshot, new(), AnalyticsScalabilityFixture.Now).Single();
        Assert.AreEqual(0, changed.WatchTime.EstimatedPlays);
        Assert.AreEqual(60d / 3600, changed.WatchHours);
    }

    [TestMethod]
    public void ViewerNameFallbackAndMissingTitlesRetainTheirApiBehavior()
    {
        var snapshot = AnalyticsScalabilityFixture.Create(1, 1);
        snapshot.People[0].Name = "";
        var analytics = new AnalyticsService();
        Assert.AreEqual("Viewer 0", analytics.Viewers(snapshot, "title-0", new(), AnalyticsScalabilityFixture.Now).Single().Name);
        var error = Assert.ThrowsException<ReportingException>(() => analytics.Viewers(snapshot, "missing", new(), AnalyticsScalabilityFixture.Now));
        Assert.AreEqual(404, error.StatusCode);
    }

    [TestMethod]
    public void RetainedIdentityEvidenceSurvivesMissingSourceMetadata()
    {
        var snapshot = AnalyticsScalabilityFixture.Create(1, 1) with
        {
            Sources = []
        };
        var analytics = new AnalyticsService();
        var title = analytics.Titles(snapshot, new(), AnalyticsScalabilityFixture.Now).Single();
        Assert.AreEqual(2, title.RecordedPlays);
        Assert.AreEqual(2, title.ProviderPlayCount);
        Assert.IsNull(title.WatchHours);
        var viewer = analytics.Viewers(snapshot, title.Item.Key, new(), AnalyticsScalabilityFixture.Now).Single();
        Assert.AreEqual(title.RecordedPlays, viewer.RecordedPlays);
        Assert.AreEqual(title.LastPlayedAt, viewer.LastPlayedAt);
    }
}
