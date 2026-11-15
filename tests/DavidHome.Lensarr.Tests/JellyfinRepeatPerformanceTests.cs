using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Integrations;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
[DoNotParallelize]
public sealed class JellyfinRepeatPerformanceTests
{
    public TestContext TestContext { get; set; } = null!;

    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task RepresentativeRepeatProfilesFreshnessAndChangedValuesInEitherConnectionOrder(bool jellyfinFirst)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        using var provider = new JellyfinImportFixture(fixture.SyncStatus)
        {
            Movies = 720,
            Series = 152,
            Episodes = 3590,
            Users = 9,
            CounterOnlyItems = 188,
            RootPosterLimit = 857,
            DistributeEpisodes = true
        };
        var connection = provider.Connection with { ImportPlaybackReporting = false, LastSuccessfulSync = fixture.Now.AddDays(-1), ServerIdentity = "server" };
        var snapshot = await provider.Connector.ReadAsync(connection, connection.LastSuccessfulSync, default);
        Assert.AreEqual(4462, snapshot.Items.Count);
        Assert.AreEqual(40482, snapshot.Counters.Count);
        Assert.AreEqual(0, snapshot.Events.Count);
        var images = new WarmArtworkFiles();
        foreach (var item in snapshot.Items)
        {
            item.FirstObservedAt = fixture.Now.AddDays(-1);
            item.LastObservedAt = fixture.Now.AddDays(-1);
            if (item.Kind != MediaKind.Episode && item.Poster is not null)
            {
                item.PosterImage = images.Add(Identity.For("poster", item.Id), connection, item.Poster);
            }
        }
        var people = snapshot.Users.Select((user, index) => new Person { Id = "profile-" + index, Name = user.Name }).ToArray();
        foreach (var (user, index) in snapshot.Users.Select((user, index) => (user, index)))
        {
            user.PersonId = people[index].Id;
            if (user.Avatar is not null)
            {
                user.AvatarImage = images.Add(Identity.For("avatar", user.Id), connection, user.Avatar);
            }
        }
        var identities = Identity.Reconcile(snapshot.Items.ToArray(), [], fixture.Now.AddDays(-1));
        identities = Identity.Reconcile(snapshot.Items.ToArray(), identities, fixture.Now);
        fixture.Plex.Snapshot = new ConnectorSnapshot { CatalogComplete = true, Items = [fixture.Movie("plex")] };
        var storageLog = new RecordingLogger<SqliteReportingStore>();
        using var sqlite = new SqliteReportingStore(fixture.DatabasePath, storageLog);
        var store = new InterceptingReportingStore(sqlite)
        {
            ConnectionOrder = connections => connections.OrderBy(item => (item.Id == "jellyfin") == jellyfinFirst ? 0 : 1).ToArray()
        };
        var history = new SyncHistoryService(store, fixture.HistoryStore, new ReportingRuntime(false), fixture.Clock, fixture.SyncLogger, fixture.Diagnostics);
        using var imageHttp = new HttpClient(new ResponseHandler(_ => throw new InvalidOperationException("Warm artwork must not make HTTP requests.")));
        var artwork = new ArtworkSyncService(new ArtworkHttpClient(imageHttp, new PlainSecrets(), images,
            NullLogger<ArtworkHttpClient>.Instance, fixture.Diagnostics), NullLogger<ArtworkSyncService>.Instance, fixture.Diagnostics);
        var sync = new SyncService(store, new CatalogService(store), fixture.Gate, [provider.Connector, fixture.Plex], new ReportingRuntime(false),
            fixture.SyncStatus, history, fixture.SamplingLogger, fixture.Diagnostics, artwork);
        var activities = new ConcurrentBag<Activity>();
        var reportingSource = ReportingActivity.Source;
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source == reportingSource,
            Sample = (ref ActivityCreationOptions<ActivityContext> options) => ActivitySamplingResult.AllData,
            ActivityStopped = activities.Add
        };
        ActivitySource.AddActivityListener(listener);
        var seedTimer = Stopwatch.StartNew();
        await store.CommitAsync(new[] { connection, fixture.Connection("plex") }.Select(ModelJson.Change)
            .Concat(snapshot.Items.Select(ModelJson.Change)).Concat(identities.Select(ModelJson.Change))
            .Concat(snapshot.Users.Select(ModelJson.Change)).Concat(people.Select(ModelJson.Change)).Concat(snapshot.Counters.Select(ModelJson.Change)));
        TestContext.WriteLine("seed: " + seedTimer.Elapsed.TotalMilliseconds + " ms; " + JsonSerializer.Serialize(storageLog.Messages));
        SqliteConnection.ClearAllPools();
        foreach (var phase in new[] { "cold-repeat", "warm-repeat", "changed-counter" })
        {
            provider.ChangeFirstCounter = phase == "changed-counter";
            activities.Clear();
            storageLog.Messages.Clear();
            fixture.SamplingLogger.Messages.Clear();
            var requestStart = provider.Requests.Count;
            var imageStart = images.Reads;
            var timer = Stopwatch.StartNew();
            await sync.RefreshAsync();
            TestContext.WriteLine(JsonSerializer.Serialize(new
            {
                configuration = GetType().Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration,
                debuggerAttached = Debugger.IsAttached,
                jellyfinFirst,
                phase,
                elapsedMs = timer.Elapsed.TotalMilliseconds,
                requests = provider.Requests.Count - requestStart,
                imageLookups = images.Reads - imageStart,
                stages = activities.GroupBy(item => item.OperationName).ToDictionary(group => group.Key,
                    group => new { count = group.Count(), milliseconds = group.Sum(item => item.Duration.TotalMilliseconds) }),
                lifecycle = fixture.SamplingLogger.Messages,
                storage = storageLog.Messages
            }));
            Assert.IsTrue(provider.Requests.Count - requestStart <= 100, "A repeat must keep HTTP work bounded by catalog and counter pages.");
            Assert.IsTrue(provider.PeakRequests <= 4, "Counter reads must retain bounded provider concurrency.");
            var storedItems = (await store.ReadAllAsync<SourceItem>()).Where(item => item.ConnectionId == connection.Id).ToArray();
            CollectionAssert.AreEquivalent(snapshot.Items.Select(item => item.Id).ToArray(), storedItems.Select(item => item.Id).ToArray());
            var storedCounters = (await store.ReadAllAsync<UsageCounter>()).Where(counter => counter.ConnectionId == connection.Id).ToArray();
            Assert.AreEqual(40482, storedCounters.Length);
            Assert.IsTrue(storedCounters.All(counter => counter.ObservedAt > snapshot.Counters.First().ObservedAt));
            var changed = storedCounters.Single(counter => counter.ExternalItemId == "movie0" && counter.ExternalUserId == "user0");
            Assert.AreEqual(phase == "changed-counter" ? 1 : 0, changed.PlayCount);
            Assert.AreEqual(phase == "changed-counter" ? DateTimeOffset.Parse("2026-11-14T23:00:00Z") : (DateTimeOffset?)null, changed.LastPlayedAt);
            Assert.AreEqual(0, (await store.ReadAllAsync<PlayEvent>()).Length);
            var run = (await fixture.HistoryStore.LatestAsync(history.Cutoff, default)).Single(item => item.ConnectionId == "jellyfin");
            Assert.AreEqual(0, run.Counts.NewItems);
            Assert.AreEqual(40482, run.Counts.UsageCounters);
            Assert.AreEqual(866, run.Counts.ImagesReused);
            Assert.AreEqual(0, run.Counts.ImagesDownloaded);
            Assert.AreEqual(0, run.Counts.PlaybackRecords);
            Assert.AreEqual(866, images.Reads - imageStart);
            Assert.IsTrue(run.ReportingReady == true && run.SourceCommitted);
        }
    }
}
