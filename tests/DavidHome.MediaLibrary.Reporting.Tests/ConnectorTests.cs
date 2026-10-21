using System.Net;
using System.Text;
using System.Text.Json;
using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Integrations;
using DavidHome.MediaLibrary.Reporting.Integrations.Jellyfin;
using DavidHome.MediaLibrary.Reporting.Integrations.Plex;
using DavidHome.MediaLibrary.Reporting.Integrations.Seerr;
using DavidHome.MediaLibrary.Reporting.Integrations.Tautulli;
using DavidHome.MediaLibrary.Reporting.Integrations.Wizarr;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class ConnectorTests
{
    [TestMethod]
    public void PlexParsesCurrentAndLegacyIdsFilesAndAddedDate()
    {
        using var json = JsonDocument.Parse("""
            {"ratingKey":"4","type":"movie","title":"Example","year":2020,"addedAt":1700000000,
             "Guid":[{"id":"TMDB://123"},{"id":"imdb://tt123"}],"guid":"com.plexapp.agents.thetvdb://456?lang=en",
             "Genre":[{"tag":"Family"}],"Label":[{"tag":"Kids"}],"Collection":[{"tag":"Favourites"}],
             "Media":[{"Part":[{"file":"/movies/example/file.mkv","size":4294967296}]}]}
            """);
        var item = PlexConnector.ParseItem(new()
        {
            Id = "p"
        }, new("1", "Movies", "movie"), json.RootElement);
        Assert.AreEqual("123", item.ProviderIds["tmdb"]);
        Assert.AreEqual("456", item.ProviderIds["tvdb"]);
        Assert.AreEqual(4294967296L, item.Files.Single().SizeBytes);
        Assert.AreEqual(DateTimeOffset.FromUnixTimeSeconds(1700000000), item.SourceAddedAt);
        CollectionAssert.Contains(item.Genres, "Family");
        CollectionAssert.Contains(item.Tags, "Kids");
    }

    [TestMethod]
    public void JellyfinKeepsUnknownSizesAndNormalizesGuidIds()
    {
        using var json = JsonDocument.Parse("""
            {"Id":"52cd0d50-2c8f-436a-a8f9-22c0db35a934","Name":"Episode","Type":"Episode",
             "SeriesId":"92cd0d50-2c8f-436a-a8f9-22c0db35a934","SeriesName":"Series","ParentIndexNumber":1,"IndexNumber":2,
             "DateCreated":"2020-04-15T12:00:00Z","ProviderIds":{"Tmdb":"123"},"Path":"/media/tv/one.mkv","RunTimeTicks":27000000000}
            """);
        var item = JellyfinConnector.ParseItem(new()
        {
            Id = "j"
        }, new("tv", "TV", "tvshows"), json.RootElement);
        Assert.AreEqual("52cd0d502c8f436aa8f922c0db35a934", item.ExternalId);
        Assert.AreEqual("92cd0d502c8f436aa8f922c0db35a934", item.SeriesExternalId);
        Assert.IsNull(item.Files.Single().SizeBytes);
        Assert.AreEqual(2700d, item.RuntimeSeconds);
        Assert.AreEqual(MediaKind.Episode, item.Kind);
    }

    [TestMethod]
    public async Task TautulliImportsGroupedReferencesAndExcludesLiveHistoryRows()
    {
        var handler = new ResponseHandler(request =>
        {
            var uri = request.RequestUri!.ToString();
            if (uri.Contains("get_server_info"))
            {
                return """{"response":{"result":"success","data":{"pms_identifier":"pms","pms_version":"1"}}} """;
            }
            if (uri.Contains("get_users"))
            {
                return """{"response":{"result":"success","data":[{"user_id":42,"friendly_name":"Sam"}]}}""";
            }
            Assert.IsTrue(uri.Contains("grouping=1"));
            Assert.IsTrue(uri.Contains("include_activity=0"));
            Assert.AreEqual("secret", request.Headers.GetValues("X-Api-Key").Single());
            Assert.IsFalse(uri.Contains("apikey="));
            return """{"response":{"result":"success","data":{"recordsFiltered":1,"data":[{"row_id":9,"reference_id":7,"media_type":"movie","rating_key":1,"user_id":42,"started":1700000000,"stopped":1700001800,"play_duration":1500,"paused_counter":300,"percent_complete":90}]}}}""";
        });
        using var client = new HttpClient(handler, disposeHandler: false);
        var http = new PlatformHttp(client, new PlainSecrets());
        var connector = new TautulliConnector(http);
        var snapshot = await connector.ReadAsync(new()
        {
            Id = "t",
            Kind = ProviderKind.Tautulli,
            BaseUrl = "https://local.test/base",
            SecretCiphertext = "secret",
            MediaServerConnectionId = "p"
        }, null, default);
        Assert.AreEqual(1, snapshot.Events.Count);
        Assert.AreEqual("7", snapshot.Events[0].SessionGroupId);
        Assert.AreEqual(1500d, snapshot.Events[0].ActiveSeconds);
        Assert.AreEqual("p", snapshot.Events[0].MediaServerConnectionId);
        Assert.IsTrue(handler.Paths.All(x => x.StartsWith("/base/api/v2")));
    }

    [TestMethod]
    public async Task WizarrAddsOnlyMembershipAndInvitationData()
    {
        var handler = new ResponseHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/api/status" => """{"users":2,"invites":4,"pending":2,"expired":1}""",
            "/api/users" => """{"users":[{"id":1,"username":"Sam","email":"sam@example.test","server":"Plex","server_type":"plex","created_at":"2025-01-01T00:00:00Z","expires":"2030-01-01T00:00:00Z"}],"count":1}""",
            "/api/invitations" => """{"invitations":[{"id":1,"code":"must-not-store","status":"used","url":"/j/secret"},{"id":2,"status":"pending"}]}""",
            _ => throw new InvalidOperationException("Unexpected endpoint")
        });
        using var client = new HttpClient(handler, disposeHandler: false);
        var http = new PlatformHttp(client, new PlainSecrets());
        var snapshot = await new WizarrConnector(http).ReadAsync(new()
        {
            Id = "w",
            Kind = ProviderKind.Wizarr,
            BaseUrl = "https://local.test",
            SecretCiphertext = "key"
        }, null, default);
        Assert.AreEqual(0, snapshot.Events.Count);
        Assert.AreEqual(0, snapshot.Counters.Count);
        Assert.AreEqual(0, snapshot.Items.Count);
        Assert.AreEqual(2, snapshot.Community!.Members);
        Assert.AreEqual(1, snapshot.Community.AcceptedInvitations);
        Assert.IsNotNull(snapshot.Users[0].JoinedAt);
        Assert.IsNull(snapshot.Users[0].MediaServerUserId);
        Assert.IsFalse(JsonSerializer.Serialize(snapshot, ModelJson.Options).Contains("must-not-store"));
    }

    [TestMethod]
    public async Task SeerrDoesNotEquatePlexCloudIdsWithPmsAccountIds()
    {
        var handler = new ResponseHandler(request => request.RequestUri!.AbsolutePath == "/api/v1/status" ? """{"version":"1"}""" : """
            {"pageInfo":{"results":1},"results":[{"id":1,"type":"tv","is4k":true,"status":2,
              "seasons":[{"seasonNumber":2}],"requestedBy":{"id":7,"plexId":1,"displayName":"Owner","email":"owner@example.test"},
              "media":{"tmdbId":42,"tvdbId":84,"mediaType":"tv"}}]}
            """);
        using var client = new HttpClient(handler, disposeHandler: false);
        var http = new PlatformHttp(client, new PlainSecrets());
        var snapshot = await new SeerrConnector(http).ReadAsync(new()
        {
            Id = "s",
            Kind = ProviderKind.Seerr,
            BaseUrl = "https://local.test",
            SecretCiphertext = "key"
        }, null, default);
        Assert.IsNull(snapshot.Users.Single().MediaServerUserId);
        Assert.AreEqual(MediaKind.Series, snapshot.Requests.Single().Kind);
        CollectionAssert.AreEqual(new[] { 2 }, snapshot.Requests.Single().Seasons);
        Assert.IsTrue(snapshot.Requests.Single().Is4K);
    }

    [TestMethod]
    public async Task JellyfinPluginUsesReportedDayAndDoesNotFetchEmptyDays()
    {
        var handler = new ResponseHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/System/Info")
            {
                return """{"Id":"server","Version":"1"}""";
            }
            if (path == "/Library/VirtualFolders")
            {
                return "[]";
            }
            if (path == "/Users")
            {
                return """[{"Id":"user","Name":"Sam"}]""";
            }
            if (path == "/user_usage_stats/PlayActivity")
            {
                return """[{"user_id":"labels_user","user_usage":{}},{"user_id":"user","user_usage":{"2025-04-03":1,"2025-04-04":0}}]""";
            }
            if (path == "/System/ActivityLog/Entries")
            {
                return """{"Items":[],"TotalRecordCount":0}""";
            }

            Assert.AreEqual("/user_usage_stats/user/2025-04-03/GetItems", path);
            return """[{"RowId":"12","Time":"18:45:00","Id":"movie","Name":"Movie","Duration":"3600"}]""";
        });
        using var client = new HttpClient(handler, disposeHandler: false);
        var http = new PlatformHttp(client, new PlainSecrets());
        var snapshot = await new JellyfinConnector(http, NullLogger<JellyfinConnector>.Instance, FakeExceptionDiagnostics.Instance).ReadAsync(new()
        {
            Id = "j",
            Kind = ProviderKind.Jellyfin,
            BaseUrl = "https://local.test",
            SecretCiphertext = "key"
        }, null, default);
        Assert.AreEqual(new DateTimeOffset(2025, 4, 3, 18, 45, 0, TimeSpan.Zero), snapshot.Events.Single().StartedAt);
        Assert.AreEqual(3600d, snapshot.Events.Single().ActiveSeconds);
        Assert.AreEqual(1, handler.Paths.Count(x => x.Contains("GetItems")));
    }

    [TestMethod]
    public async Task MalformedJellyfinPageCannotBeTreatedAsAnEmptyCatalog()
    {
        var handler = new ResponseHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/System/Info" => """{"Id":"server","Version":"1"}""",
            "/Library/VirtualFolders" => """[{"ItemId":"library","Name":"Movies","CollectionType":"movies"}]""",
            "/Users" => "[]",
            _ => """{"error":"incompatible proxy response"}"""
        });
        using var client = new HttpClient(handler, disposeHandler: false);
        var http = new PlatformHttp(client, new PlainSecrets());
        await Assert.ThrowsExceptionAsync<ReportingException>(() => new JellyfinConnector(http, NullLogger<JellyfinConnector>.Instance, FakeExceptionDiagnostics.Instance).ReadAsync(new()
        {
            Id = "j",
            Kind = ProviderKind.Jellyfin,
            BaseUrl = "https://local.test",
            SecretCiphertext = "key"
        }, null, default));
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MissingPluginFallsBackButAFailedDayAbortsImport(bool pluginDiscovered)
    {
        var handler = new ResponseHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/System/Info")
            {
                return """{"Id":"server","Version":"1"}""";
            }
            if (path == "/Library/VirtualFolders" || path == "/Users")
            {
                return "[]";
            }
            if (pluginDiscovered && path == "/user_usage_stats/PlayActivity")
            {
                return """[{"user_id":"user","user_usage":{"2025-04-03":1}}]""";
            }
            throw new PlatformResponseException(HttpStatusCode.NotFound);
        });
        using var client = new HttpClient(handler, disposeHandler: false);
        var http = new PlatformHttp(client, new PlainSecrets());
        var read = new JellyfinConnector(http, NullLogger<JellyfinConnector>.Instance, FakeExceptionDiagnostics.Instance).ReadAsync(new()
        {
            Id = "j",
            Kind = ProviderKind.Jellyfin,
            BaseUrl = "https://local.test",
            SecretCiphertext = "key"
        }, null, default);
        if (pluginDiscovered)
        {
            await Assert.ThrowsExceptionAsync<PlatformResponseException>(() => read);
        }
        else
        {
            var snapshot = await read;
            Assert.IsNull(snapshot.DetailedHistoryFrom);
            Assert.IsTrue(snapshot.Warnings.Any(x => x.Contains("not installed")));
        }
    }

}
