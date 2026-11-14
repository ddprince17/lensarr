using System.Collections.Concurrent;
using System.Diagnostics;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
[DoNotParallelize]
public sealed class HistoryInvalidationTests
{
    [TestMethod]
    public async Task WatermarkOnlyReselectsCrossingObservationsAndMatchesCanonicalPrecedenceInBothDirections()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var before = fixture.Now.AddHours(-2);
        var after = fixture.Now;
        var authority = fixture.Connection("tautulli", ProviderKind.Tautulli) with
        {
            MediaServerConnectionId = "plex",
            DetailedHistoryFrom = fixture.Now.AddDays(-30),
            LastSuccessfulSync = before
        };
        var play = new PlayEvent
        {
            Id = "edge",
            ConnectionId = "plex",
            MediaServerConnectionId = "plex",
            ExternalItemId = "edge-item",
            ExternalUserId = "u",
            ExternalEventId = "edge",
            Evidence = EvidenceKind.ObservedSession,
            StartedAt = fixture.Now.AddHours(-1),
            EndedAt = fixture.Now.AddMinutes(-30),
            ActiveSeconds = 180
        };
        await fixture.Store.CommitAsync([
            ModelJson.Change(fixture.Connection("plex")), ModelJson.Change(fixture.Connection("jf", ProviderKind.Jellyfin)), ModelJson.Change(authority),
            ModelJson.Change(play), ModelJson.Change(play with { Id = "active", ExternalEventId = "active", ExternalItemId = "active-item", Finalized = false }),
            ModelJson.Change(play with { Id = "unrelated", ExternalEventId = "unrelated", MediaServerConnectionId = "jf", ConnectionId = "jf" }),
            ModelJson.Change(play with { Id = "old", ExternalEventId = "old", ExternalItemId = "old-item", StartedAt = before.AddDays(-40), EndedAt = before.AddDays(-40).AddMinutes(3) })
        ]);
        await AssertCanonicalSelectionAsync(fixture);
        var activities = new ConcurrentBag<Activity>();
        using var listener = Observe(activities);
        await fixture.Store.WriteAsync(authority with { LastSuccessfulSync = after });
        Assert.AreEqual(1, Partitions(activities).Length);
        Assert.IsFalse((bool)Partitions(activities).Single().GetTagItem("reporting.force")!);
        CollectionAssert.DoesNotContain(await SelectedAsync(fixture), "edge");
        CollectionAssert.Contains(await SelectedAsync(fixture), "active");
        await AssertCanonicalSelectionAsync(fixture);

        activities.Clear();
        await fixture.Store.WriteAsync(authority);
        Assert.AreEqual(1, Partitions(activities).Length);
        Assert.AreEqual(1, Convert.ToInt32(Partitions(activities).Single().GetTagItem("reporting.events.rewritten")));
        CollectionAssert.Contains(await SelectedAsync(fixture), "edge");
        await AssertCanonicalSelectionAsync(fixture);
    }

    [TestMethod]
    public async Task CoverageFloorAndServerAssociationChangesRetainPrecedenceWithoutTouchingOtherServers()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var authority = fixture.Connection("tautulli", ProviderKind.Tautulli) with
        {
            MediaServerConnectionId = "plex",
            DetailedHistoryFrom = fixture.Now.AddDays(-1),
            LastSuccessfulSync = fixture.Now
        };
        var play = new PlayEvent
        {
            Id = "covered",
            ConnectionId = "plex",
            MediaServerConnectionId = "plex",
            ExternalItemId = "movie",
            ExternalEventId = "covered",
            Evidence = EvidenceKind.ObservedSession,
            StartedAt = fixture.Now.AddHours(-1),
            ActiveSeconds = 120
        };
        await fixture.Store.CommitAsync([
            ModelJson.Change(fixture.Connection("plex")), ModelJson.Change(fixture.Connection("other")), ModelJson.Change(authority),
            ModelJson.Change(play), ModelJson.Change(play with { Id = "other", ConnectionId = "other", MediaServerConnectionId = "other" })
        ]);
        var activities = new ConcurrentBag<Activity>();
        using var listener = Observe(activities);
        await fixture.Store.WriteAsync(authority with { DetailedHistoryFrom = fixture.Now.AddMinutes(-10) });
        Assert.AreEqual(1, Partitions(activities).Length);
        await AssertCanonicalSelectionAsync(fixture);
        activities.Clear();
        await fixture.Store.WriteAsync(authority with { MediaServerConnectionId = "other" });
        Assert.AreEqual(2, Partitions(activities).Length);
        await AssertCanonicalSelectionAsync(fixture);
    }

    [TestMethod]
    public async Task IdentityRemappingRewritesOnlyItsOwnTitleAndRollsBackCanonicalChangesOnProjectionFailure()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var seed = AnalyticsScalabilityFixture.Create(4, 4);
        await fixture.Store.CommitAsync(seed.Connections.Select(ModelJson.Change).Concat(seed.Sources.Select(ModelJson.Change))
            .Concat(seed.Identities.Select(ModelJson.Change)).Concat(seed.Events.Select(ModelJson.Change)));
        var identity = seed.Identities[0];
        var activities = new ConcurrentBag<Activity>();
        using var listener = Observe(activities);
        await fixture.Store.CommitAsync([
            new StoredChange(nameof(ContentIdentity), identity.Id, null), ModelJson.Change(identity with { Id = "remapped" })
        ]);
        Assert.AreEqual(2, Partitions(activities).Length);
        Assert.AreEqual(2, Partitions(activities).Sum(activity => Convert.ToInt32(activity.GetTagItem("reporting.events.rewritten"))));
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM reporting_events WHERE title='remapped'";
        Assert.AreEqual(2L, await command.ExecuteScalarAsync());
        command.CommandText = "CREATE TRIGGER reject_projection BEFORE INSERT ON reporting_events BEGIN SELECT RAISE(ABORT,'fixture projection failure'); END";
        await command.ExecuteNonQueryAsync();
        await Assert.ThrowsExceptionAsync<SqliteException>(() => fixture.Store.WriteAsync(seed.Connections[0] with { EstimateWatchTime = false }));
        Assert.IsTrue((await fixture.Store.ReadAsync<Connection>("plex"))!.EstimateWatchTime);
        command.CommandText = "DROP TRIGGER reject_projection";
        await command.ExecuteNonQueryAsync();
        using var reopened = new SqliteReportingStore(fixture.DatabasePath);
        await reopened.InitializeAsync();
        await AssertCanonicalSelectionAsync(fixture);
        command.CommandText = "SELECT count(*) FROM reporting_events WHERE title='remapped'";
        Assert.AreEqual(2L, await command.ExecuteScalarAsync());
    }

    private static Activity[] Partitions(ConcurrentBag<Activity> activities) =>
        activities.Where(activity => activity.OperationName == "reporting.history.partition").ToArray();

    [TestMethod]
    public async Task NewCatalogIdentityWithoutPlaybackDoesNotScheduleEmptyHistoryPartitions()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        await fixture.Store.WriteAsync(fixture.Movie("plex"));
        var activities = new ConcurrentBag<Activity>();
        using var listener = Observe(activities);
        await fixture.Catalog.ReconcileAsync();
        Assert.AreEqual(0, Partitions(activities).Length);
        Assert.AreEqual(1, (await fixture.Catalog.ReadCatalogAsync()).Titles.Length);
    }

    private static ActivityListener Observe(ConcurrentBag<Activity> activities)
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = source => source == ReportingActivity.Source,
            Sample = (ref ActivityCreationOptions<ActivityContext> options) => ActivitySamplingResult.AllData,
            ActivityStopped = activities.Add
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }

    private static async Task AssertCanonicalSelectionAsync(TestFixture fixture)
    {
        var expected = AnalyticsService.SelectEvents(await fixture.Catalog.ReadAsync()).Select(play => play.Id).ToArray();
        CollectionAssert.AreEquivalent(expected, await SelectedAsync(fixture));
    }

    private static async Task<string[]> SelectedAsync(TestFixture fixture)
    {
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT id FROM reporting_events ORDER BY id";
        await using var reader = await command.ExecuteReaderAsync();
        var result = new List<string>();
        while (await reader.ReadAsync())
        {
            result.Add(reader.GetString(0));
        }
        return result.ToArray();
    }
}
