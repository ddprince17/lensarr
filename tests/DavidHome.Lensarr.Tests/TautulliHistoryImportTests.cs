using System.Text.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Integrations;
using DavidHome.Lensarr.Integrations.Plex;
using DavidHome.Lensarr.Integrations.Tautulli;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class TautulliHistoryImportTests
{
    [DataTestMethod]
    [DataRow(0, false)]
    [DataRow(1, true)]
    public async Task ImportCapturesHistoricalEpisodeIdentityAndBackfillsBeforeTrustingTheCheckpoint(int version, bool incremental)
    {
        var requests = new List<string>();
        var handler = new ResponseHandler(request =>
        {
            requests.Add(request.RequestUri!.Query);
            return Response(request);
        });
        using var client = new HttpClient(handler);
        var connector = new TautulliConnector(new PlatformHttp(client, new PlainSecrets()));
        var snapshot = await connector.ReadAsync(new()
        {
            Id = "tautulli",
            Kind = ProviderKind.Tautulli,
            BaseUrl = "https://local.test",
            MediaServerConnectionId = "plex",
            PlaybackHistoryVersion = version
        }, DateTimeOffset.UtcNow.AddDays(-2), default);

        Assert.AreEqual(incremental, requests.Single(path => path.Contains("get_history")).Contains("&after="));
        Assert.AreEqual(1, snapshot.PlaybackHistoryVersion);
        Assert.AreEqual("51502", snapshot.Events.Single().ExternalItemId);
        Assert.AreEqual(new PlaybackContentIdentity
        {
            Kind = MediaKind.Episode,
            Guid = "plex://episode/survivor",
            Title = "My Messy, Sweet Little Friend",
            Year = 2024,
            SeriesTitle = "Survivor",
            SeasonNumber = 46,
            EpisodeNumber = 12
        }, snapshot.Events.Single().ContentIdentity);
        if (!incremental)
        {
            Assert.AreEqual(DateTimeOffset.MinValue, snapshot.DetailedHistoryFrom);
        }
    }

    [TestMethod]
    public async Task NormalResyncReimportsAnExistingFalseMatchAndRepairsIndexedAndMemoryReports()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteManyAsync([
            fixture.Connection("plex") with { ServerIdentity = "pms" },
            fixture.Connection("tautulli", ProviderKind.Tautulli) with
            {
                MediaServerConnectionId = "plex", DetailedHistoryFrom = DateTimeOffset.MinValue
            }
        ]);
        var series = fixture.Movie("plex", "51491") with { Kind = MediaKind.Series, Title = "Nobody Wants This", Year = 2024 };
        var episode = fixture.Movie("plex", "51502") with
        {
            Kind = MediaKind.Episode,
            Title = "When Noah Met Joanne",
            SeriesExternalId = series.ExternalId,
            SeriesTitle = series.Title,
            SeasonNumber = 2,
            EpisodeNumber = 10,
            ContentGuid = "plex://episode/nobody-wants-this"
        };
        await fixture.SeedAsync(series, episode);
        var eventId = Identity.For("tautulli", "history", "7");
        await fixture.Store.WriteAsync(new Person { Id = "viewer", Name = "Viewer" });
        await fixture.Store.WriteAsync(new ExternalUser
        {
            Id = Identity.For("tautulli", "42"),
            ConnectionId = "tautulli",
            ExternalId = "42",
            PersonId = "viewer",
            Name = "Viewer"
        });
        await fixture.Store.WriteAsync(new PlayEvent
        {
            Id = eventId,
            ConnectionId = "tautulli",
            MediaServerConnectionId = "plex",
            ExternalItemId = "51502",
            ExternalEventId = "7",
            ExternalUserId = "42",
            StartedAt = fixture.Now.AddYears(-2),
            ActiveSeconds = 3878,
            Evidence = EvidenceKind.DetailedSession,
            Title = "Survivor - My Messy, Sweet Little Friend"
        });
        Assert.AreEqual(1, (await fixture.Queries.TitlesAsync(new())).Items.Single().RecordedPlays);
        var requests = new List<string>();
        var handler = new ResponseHandler(request =>
        {
            requests.Add(request.RequestUri!.Query);
            return Response(request);
        });
        using var client = new HttpClient(handler);
        var connector = new TautulliConnector(new PlatformHttp(client, new PlainSecrets()));
        var sync = new SyncService(fixture.Store, fixture.Catalog, fixture.Gate, [connector], new(false), fixture.SyncStatus,
            fixture.History, fixture.SamplingLogger, fixture.Diagnostics);

        await sync.RefreshConnectionAsync("tautulli", "admin", default);

        Assert.IsFalse(requests.Single(path => path.Contains("get_history")).Contains("&after="));
        Assert.AreEqual(1, (await fixture.Store.ReadAsync<Connection>("tautulli"))!.PlaybackHistoryVersion);
        var retained = (await fixture.Store.ReadAllAsync<PlayEvent>()).Single();
        Assert.AreEqual(eventId, retained.Id);
        Assert.AreEqual("Survivor", retained.ContentIdentity!.SeriesTitle);
        Assert.IsTrue(retained.ContentIdentityMismatch);
        var snapshot = await fixture.Catalog.ReadAsync();
        var memory = fixture.Analytics.Titles(snapshot, new(), fixture.Now).Single();
        var indexed = (await fixture.Queries.TitlesAsync(new())).Items.Single();
        Assert.AreEqual(0, memory.RecordedPlays);
        Assert.AreEqual(0, indexed.RecordedPlays);
        Assert.AreEqual(0, indexed.UniqueViewers);
        Assert.IsNull(indexed.WatchHours);
        Assert.IsNull(indexed.LastPlayedAt);
        Assert.AreEqual(0, (await fixture.Queries.ViewersAsync(indexed.Item.Key, new())).Items.Length);

        await sync.RefreshConnectionAsync("tautulli", "admin", default);
        Assert.IsTrue(requests.Last(path => path.Contains("get_history")).Contains("&after="));
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<PlayEvent>()).Length);
        Assert.AreEqual(0, (await fixture.Queries.TitlesAsync(new())).Items.Single().RecordedPlays);
    }

    [TestMethod]
    public void PlexCatalogPreservesTheContentGuidSeparatelyFromTheReusableRatingKey()
    {
        using var row = JsonDocument.Parse("""{"ratingKey":"51502","type":"episode","title":"When Noah Met Joanne","guid":"plex://episode/nobody-wants-this"}""");

        var item = PlexConnector.ParseItem(new() { Id = "plex" }, new("tv", "TV", "show"), row.RootElement);

        Assert.AreEqual("51502", item.ExternalId);
        Assert.AreEqual("plex://episode/nobody-wants-this", item.ContentGuid);
    }

    private static string Response(HttpRequestMessage request)
    {
        var uri = request.RequestUri!.ToString();
        if (uri.Contains("get_server_info"))
        {
            return """{"response":{"result":"success","data":{"pms_identifier":"pms","pms_version":"1"}}}""";
        }
        if (uri.Contains("get_users"))
        {
            return """{"response":{"result":"success","data":[{"user_id":42,"friendly_name":"Viewer"}]}}""";
        }

        return """
            {"response":{"result":"success","data":{"recordsFiltered":1,"data":[{
                "row_id":9,"reference_id":7,"media_type":"episode","rating_key":51502,"user_id":42,
                "started":1715911369,"stopped":1715915392,"play_duration":3878,"percent_complete":100,
                "guid":"plex://episode/survivor","title":"My Messy, Sweet Little Friend","year":2024,
                "grandparent_title":"Survivor","parent_media_index":46,"media_index":12,
                "full_title":"Survivor - My Messy, Sweet Little Friend"
            }]}}}
            """;
    }
}
