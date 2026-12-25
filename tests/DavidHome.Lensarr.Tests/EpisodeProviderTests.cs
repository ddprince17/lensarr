using System.Text.Json;
using DavidHome.Lensarr.Integrations;
using DavidHome.Lensarr.Integrations.Plex;
using DavidHome.Lensarr.Integrations.Jellyfin;
using DavidHome.Lensarr.Integrations.Servarr;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class EpisodeProviderTests
{
    [TestMethod]
    public async Task ExactSonarrParentAndFileMappingUseOnlyTheEpisodeMonitorEndpoint()
    {
        var monitored = true;
        var handler = new RecordingProviderHandler(request =>
        {
            if (request.Method == HttpMethod.Put)
            {
                Assert.AreEqual("/api/v3/episode/monitor", request.RequestUri!.AbsolutePath);
                monitored = false;
                return "[]";
            }
            return request.RequestUri!.AbsolutePath switch
            {
                "/api/v3/series" => """[{"id":42,"tvdbId":123}]""",
                "/api/v3/episodefile" => """[{"id":99,"path":"/tv/one.mkv","size":1000}]""",
                "/api/v3/episode" => "[{\"id\":7,\"seriesId\":42,\"tvdbId\":999,\"seasonNumber\":0,\"episodeNumber\":1,\"episodeFileId\":99,\"monitored\":" + monitored.ToString().ToLowerInvariant() + "}]",
                _ => throw new InvalidOperationException("Unexpected provider route")
            };
        });
        using var client = new HttpClient(handler);
        var connector = new ServarrConnector(new PlatformHttp(client, new PlainSecrets()), ProviderKind.Sonarr);
        var connection = new Connection { Id = "sonarr", Kind = ProviderKind.Sonarr, BaseUrl = "http://provider.test" };
        var parent = new SourceItem { Id = "parent", Kind = MediaKind.Series, ConnectionId = "plex", ExternalId = "show", ProviderIds = new() { ["tvdb"] = "123" } };
        var episode = new SourceItem { Id = "leaf", Kind = MediaKind.Episode, ConnectionId = "plex", ExternalId = "ep", SeriesExternalId = "show", SeasonNumber = 0, EpisodeNumber = 1, ProviderIds = new() { ["tvdb"] = "999" }, Files = [new("/tv/one.mkv", 1000)] };
        var plan = await connector.ReviewEpisodesAsync(connection, parent, [episode], default);
        CollectionAssert.AreEqual(new[] { 7 }, plan.EpisodeIds);
        Assert.AreEqual("123", plan.SeriesTvdbId);
        await connector.UnmonitorEpisodesAsync(connection, parent, [episode], plan, default);
        var mutation = handler.Requests.Single(request => request.Method == HttpMethod.Put);
        using var body = JsonDocument.Parse(mutation.Body);
        Assert.IsFalse(body.RootElement.GetProperty("monitored").GetBoolean());
        Assert.AreEqual(7, body.RootElement.GetProperty("episodeIds")[0].GetInt32());
        Assert.IsFalse(handler.Requests.Any(request => request.Method == HttpMethod.Delete || request.Method == HttpMethod.Put && request.Path.Contains("/series")));
        parent.ProviderIds["tvdb"] = "999";
        await Assert.ThrowsExceptionAsync<ReportingException>(() => connector.ReviewEpisodesAsync(connection, parent, [episode], default));
    }

    [TestMethod]
    public async Task SonarrSharedFileAndChangedAddressesFailBeforeAnyMutation()
    {
        var extra = false;
        var reusedId = false;
        var id = 7;
        var handler = new RecordingProviderHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/api/v3/series" => """[{"id":42,"tvdbId":123}]""",
            "/api/v3/episodefile" => """[{"id":99,"path":"/tv/one.mkv","size":1000}]""",
            _ => "[{\"id\":" + id + ",\"seriesId\":42,\"tvdbId\":999,\"seasonNumber\":1,\"episodeNumber\":1,\"episodeFileId\":99}" + (extra ? ",{\"id\":" + (reusedId ? id : 8) + ",\"seriesId\":42,\"seasonNumber\":1,\"episodeNumber\":2,\"episodeFileId\":99}" : "") + "]"
        });
        using var client = new HttpClient(handler);
        var connector = new ServarrConnector(new PlatformHttp(client, new PlainSecrets()), ProviderKind.Sonarr);
        var connection = new Connection { Kind = ProviderKind.Sonarr, BaseUrl = "http://provider.test" };
        var parent = new SourceItem { Kind = MediaKind.Series, ConnectionId = "p", ExternalId = "show", ProviderIds = new() { ["tvdb"] = "123" } };
        var episode = new SourceItem { Id = "ep", Kind = MediaKind.Episode, ConnectionId = "p", SeriesExternalId = "show", SeasonNumber = 1, EpisodeNumber = 1, Files = [new("/tv/one.mkv", 1000)] };
        var plan = await connector.ReviewEpisodesAsync(connection, parent, [episode], default);
        id = 9;
        await Assert.ThrowsExceptionAsync<ReportingException>(() => connector.UnmonitorEpisodesAsync(connection, parent, [episode], plan, default));
        extra = true;
        await Assert.ThrowsExceptionAsync<ReportingException>(() => connector.ReviewEpisodesAsync(connection, parent, [episode], default));
        reusedId = true;
        await Assert.ThrowsExceptionAsync<ReportingException>(() => connector.ReviewEpisodesAsync(connection, parent, [episode], default));
        Assert.IsTrue(handler.Requests.All(request => request.Method == HttpMethod.Get));
    }

    [TestMethod]
    public async Task ProviderLeafDeletesNeverUseTheSeriesAddressAndVersionGroupingIsRetained()
    {
        var handler = new RecordingProviderHandler(_ => "{}");
        using var client = new HttpClient(handler);
        var http = new PlatformHttp(client, new PlainSecrets());
        using var plexJson = JsonDocument.Parse("""{"ratingKey":"episode","type":"episode","grandparentRatingKey":"series","parentIndex":1,"index":2,"Media":[{"id":12,"Part":[{"id":13,"file":"/tv/a.mkv","size":1000}]},{"id":14,"Part":[{"id":15,"file":"/tv/b.mkv","size":2000}]}]}""");
        var connection = new Connection { Id = "p", Kind = ProviderKind.Plex, BaseUrl = "http://provider.test" };
        var episode = PlexConnector.ParseItem(connection, new("tv", "TV", "show"), plexJson.RootElement);
        Assert.IsTrue(episode.ItemDeletionVerified);
        CollectionAssert.AreEqual(new[] { "12", "14" }, episode.Files.Select(file => file.MediaId).ToArray());
        CollectionAssert.AreEqual(new[] { "13", "15" }, episode.Files.Select(file => file.PartId).ToArray());
        await new PlexConnector(http, new PlexUserDirectoryClient(client, new PlainSecrets()), NullLogger<PlexConnector>.Instance, FakeExceptionDiagnostics.Instance).DeleteAsync(connection, episode, default);
        StringAssert.Contains(handler.Requests.Last().Path, "/library/metadata/episode");
        Assert.IsFalse(handler.Requests.Last().Path.Contains("series"));
        using var jellyJson = JsonDocument.Parse("""{"Id":"11111111111111111111111111111111","Type":"Episode","Path":"/tv/a.mkv","SeriesId":"22222222222222222222222222222222","ParentIndexNumber":1,"IndexNumber":2,"MediaSources":[{"Id":"11111111111111111111111111111111","Path":"/tv/a.mkv","Size":1000},{"Id":"33333333333333333333333333333333","Path":"/tv/b.mkv","Size":2000}]}""");
        var jelly = JellyfinConnector.ParseItem(new() { Id = "j" }, new("tv", "TV", "tvshows"), jellyJson.RootElement);
        Assert.IsFalse(jelly.ItemDeletionVerified);
        Assert.AreEqual(2, jelly.Files.Count);
    }
    [DataTestMethod]
    [DataRow("container", true)]
    [DataRow("row", true)]
    [DataRow("conflict", false)]
    [DataRow("missing", false)]
    [DataRow("moved", false)]
    [DataRow("uuid", false)]
    public async Task PlexFreshMembershipUsesActualMetadataRatherThanAnApprovedWrapper(string mode, bool accepted)
    {
        var handler = new RecordingProviderHandler(_ => JsonSerializer.Serialize(new
        {
            MediaContainer = new
            {
                librarySectionID = mode is "missing" or "row" ? null : mode == "moved" ? "2" : "1",
                librarySectionUUID = mode == "uuid" ? "replaced" : "section-original",
                Metadata = new[] { new { ratingKey = "leaf", type = "episode", librarySectionID = mode == "row" ? "1" : mode == "conflict" ? "2" : null } }
            }
        }));
        using var client = new HttpClient(handler);
        var connector = new PlexConnector(new PlatformHttp(client, new PlainSecrets()), new PlexUserDirectoryClient(client, new PlainSecrets()), NullLogger<PlexConnector>.Instance, FakeExceptionDiagnostics.Instance);
        var connection = new Connection { Id = "p", Kind = ProviderKind.Plex, BaseUrl = "http://provider.test", LibraryIds = ["1"] };
        var item = new SourceItem { Id = "leaf", ExternalId = "leaf", Kind = MediaKind.Episode, LibraryId = "1", LibraryUuid = "section-original" };
        if (accepted)
        {
            var inventory = (await connector.ReadForDeletionAsync(connection, item, default)).Items.ToArray();
            Assert.AreEqual("1", inventory.Single().LibraryId);
        }
        else
        {
            await Assert.ThrowsExceptionAsync<ReportingException>(() => connector.ReadForDeletionAsync(connection, item, default));
        }
        Assert.IsTrue(handler.Requests.All(request => request.Method == HttpMethod.Get));
    }

    [TestMethod]
    public async Task PlexLibraryEvidenceIsCheckedOnEveryFreshInventoryPage()
    {
        var handler = new RecordingProviderHandler(request =>
        {
            var leaves = request.RequestUri!.AbsolutePath.EndsWith("allLeaves");
            var first = !leaves || request.Headers.GetValues("X-Plex-Container-Start").Single() == "0";
            return JsonSerializer.Serialize(new
            {
                MediaContainer = new
                {
                    librarySectionID = first ? 1 : 2,
                    totalSize = leaves ? 201 : 1,
                    Metadata = Enumerable.Range(first ? 0 : 200, leaves && first ? 200 : 1).Select(number => new
                    { ratingKey = leaves ? "leaf" + number : "show", type = leaves ? "episode" : "show", grandparentRatingKey = leaves ? "show" : null })
                }
            });
        });
        using var client = new HttpClient(handler);
        var connector = new PlexConnector(new PlatformHttp(client, new PlainSecrets()), new PlexUserDirectoryClient(client, new PlainSecrets()), NullLogger<PlexConnector>.Instance, FakeExceptionDiagnostics.Instance);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => connector.ReadForDeletionAsync(new Connection { Id = "p", Kind = ProviderKind.Plex, BaseUrl = "http://provider.test" },
            new SourceItem { ExternalId = "show", Kind = MediaKind.Series, LibraryId = "1" }, default));
        Assert.IsTrue(handler.Requests.All(request => request.Method == HttpMethod.Get));
    }

    [DataTestMethod]
    [DataRow("positive", true)]
    [DataRow("moved", false)]
    [DataRow("ambiguous", false)]
    [DataRow("missing", false)]
    [DataRow("incomplete", false)]
    public async Task JellyfinRequiresAnExactSeriesInTheVirtualLibraryAndContainedEpisodeFiles(string mode, bool accepted)
    {
        const string series = "{\"Id\":\"show\",\"Name\":\"Series\",\"Type\":\"Series\"}";
        const string leaf = "{\"Id\":\"leaf\",\"Name\":\"Episode\",\"Type\":\"Episode\",\"SeriesId\":\"show\",\"ParentIndexNumber\":0,\"IndexNumber\":1,\"Path\":\"/tv/a.mkv\"}";
        var handler = new RecordingProviderHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/Library/VirtualFolders")
            {
                return mode == "missing" ? "[{\"ItemId\":\"other-library\",\"Name\":\"Same name\",\"CollectionType\":\"tvshows\"}]" :
                    "[{\"ItemId\":\"library\",\"Name\":\"Same name\",\"CollectionType\":\"tvshows\",\"Locations\":[\"/tv\"]}" + (mode == "ambiguous" ? ",{\"ItemId\":\"library\",\"Name\":\"Second\"}" : "") + "]";
            }
            if (path == "/Items/show")
            {
                return series;
            }
            var library = request.RequestUri.Query.Contains("parentId=library");
            var episodes = request.RequestUri.Query.Contains("includeItemTypes=Episode");
            if (library)
            {
                StringAssert.Contains(request.RequestUri.Query, "searchTerm=Series");
                Assert.IsFalse(episodes);
            }
            var content = episodes ? mode == "moved" ? leaf.Replace("/tv/", "/tv-other/") : leaf : series;
            return "{\"Items\":[" + content + "],\"TotalRecordCount\":" + (mode == "incomplete" && library ? 2 : 1) + "}";
        });
        using var client = new HttpClient(handler);
        var connector = new JellyfinConnector(new PlatformHttp(client, new PlainSecrets()), NullLogger<JellyfinConnector>.Instance, FakeExceptionDiagnostics.Instance);
        var connection = new Connection { Id = "j", Kind = ProviderKind.Jellyfin, BaseUrl = "http://provider.test", LibraryIds = ["library"] };
        var item = new SourceItem { ExternalId = "show", Kind = MediaKind.Series, LibraryId = "library" };
        if (accepted)
        {
            Assert.AreEqual(2, (await connector.ReadForDeletionAsync(connection, item, default)).Items.Count);
        }
        else
        {
            await Assert.ThrowsExceptionAsync<ReportingException>(() => connector.ReadForDeletionAsync(connection, item, default));
        }
        Assert.IsTrue(handler.Requests.All(request => request.Method == HttpMethod.Get && !request.Path.Contains("Ids=") && !request.Path.Contains("Ancestors")));
    }


    [TestMethod]
    public async Task PlexCleanupQueriesOnlyTheSelectedRatingKeySinceTheLastImport()
    {
        var time = DateTimeOffset.UtcNow.AddHours(-6);
        using var handler = new RecordingProviderHandler(_ => """
            {"MediaContainer":{"size":2,"totalSize":2,"offset":0,"Metadata":[
              {"type":"episode","historyKey":"watch1","accountID":2,"ratingKey":"leaf","title":"Quiet day","viewedAt":1700000000,"duration":42000},
              {"type":"movie","historyKey":"watch2","accountID":3,"ratingKey":"unrelated","viewedAt":1700000100}]}}
            """);
        using var client = new HttpClient(handler);
        var connector = new PlexConnector(new PlatformHttp(client, new PlainSecrets()), new PlexUserDirectoryClient(client, new PlainSecrets()),
            NullLogger<PlexConnector>.Instance, FakeExceptionDiagnostics.Instance);
        var connection = new Connection { Id = "p", Kind = ProviderKind.Plex, BaseUrl = "http://provider.test", LastAttempt = time };
        var root = new SourceItem { ExternalId = "series", Kind = MediaKind.Series };
        var episode = new SourceItem { ExternalId = "leaf", Kind = MediaKind.Episode, SeriesExternalId = "series" };
        var usage = await connector.ReadUsageForDeletionAsync(connection, root, [root, episode], default);
        var request = handler.Requests.Single();
        Assert.AreEqual(HttpMethod.Get, request.Method);
        StringAssert.StartsWith(request.Path, "/status/sessions/history/all?");
        StringAssert.Contains(request.Path, "metadataItemID=series");
        StringAssert.Contains(Uri.UnescapeDataString(request.Path), "viewedAt>=" + (time.ToUnixTimeSeconds() - 60));
        var play = usage.Events.Single();
        Assert.AreEqual("leaf", play.ExternalItemId);
        Assert.AreEqual("Quiet day", play.Title);
        Assert.AreEqual(42d, play.RuntimeSeconds);
    }

    [DataTestMethod]
    [DataRow("{}")]
    [DataRow("{\"MediaContainer\":{}}")]
    [DataRow("{\"MediaContainer\":{\"size\":1,\"Metadata\":[]}}")]
    [DataRow("{\"MediaContainer\":{\"size\":0,\"totalSize\":1}}")]
    public async Task PlexCleanupRejectsMissingOrTruncatedHistoryAndActiveSessionEvidence(string body)
    {
        using var handler = new RecordingProviderHandler(_ => body);
        using var client = new HttpClient(handler);
        var connector = new PlexConnector(new PlatformHttp(client, new PlainSecrets()), new PlexUserDirectoryClient(client, new PlainSecrets()),
            NullLogger<PlexConnector>.Instance, FakeExceptionDiagnostics.Instance);
        var connection = new Connection { Id = "p", Kind = ProviderKind.Plex, BaseUrl = "http://provider.test" };
        var movie = new SourceItem { ExternalId = "movie", Kind = MediaKind.Movie };
        await Assert.ThrowsExceptionAsync<ReportingException>(() => connector.ReadUsageForDeletionAsync(connection, movie, [movie], default));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => connector.ActiveAsync(connection, default));
    }

    [TestMethod]
    public async Task PlexWatchedMetadataAndResumePositionAreCapturedWithTheExactInventory()
    {
        using var handler = new RecordingProviderHandler(_ => """
            {"MediaContainer":{"size":1,"librarySectionID":1,"Metadata":[
              {"type":"movie","ratingKey":"42","title":"Quiet day","lastViewedAt":1700000000,"viewCount":3,"viewOffset":17000}]}}
            """);
        using var client = new HttpClient(handler);
        var connector = new PlexConnector(new PlatformHttp(client, new PlainSecrets()), new PlexUserDirectoryClient(client, new PlainSecrets()),
            NullLogger<PlexConnector>.Instance, FakeExceptionDiagnostics.Instance);
        var connection = new Connection { Id = "p", Kind = ProviderKind.Plex, BaseUrl = "http://provider.test" };
        var item = new SourceItem { ExternalId = "42", Kind = MediaKind.Movie, LibraryId = "1" };
        var snapshot = await connector.ReadForDeletionAsync(connection, item, default);
        var activity = snapshot.Counters.Single();
        Assert.AreEqual(item.ExternalId, activity.ExternalItemId);
        Assert.AreEqual(string.Empty, activity.ExternalUserId);
        Assert.AreEqual(DateTimeOffset.FromUnixTimeSeconds(1700000000), activity.LastPlayedAt);
        Assert.AreEqual(3, activity.PlayCount);
        Assert.IsTrue(activity.HasResumePosition);
        Assert.AreEqual(0, snapshot.Events.Count);
        Assert.AreEqual(1, handler.Requests.Count);
        StringAssert.Contains(handler.Requests.Single().Path, "skipRefresh=1");
        StringAssert.Contains(handler.Requests.Single().Path, "checkFileAvailability=1");
    }

    [DataTestMethod]
    [DataRow("exists", false, "0", "0")]
    [DataRow("accessible", false, "0", "0")]
    [DataRow("exists", true, "invalid", "0")]
    [DataRow("exists", true, "0", "invalid")]
    [DataRow("exists", true, "0", "-1")]
    public async Task PlexRetainsUnavailableFilesAndUnverifiablePlayback(string field, bool available, string viewCount, string offset)
    {
        var part = new Dictionary<string, object> { ["file"] = "/movies/file.mkv", ["id"] = 4, [field] = available };
        var movie = new
        {
            type = "movie",
            ratingKey = "42",
            viewCount,
            viewOffset = offset,
            Media = new[] { new { id = 3, Part = new[] { part } } }
        };
        using var handler = new RecordingProviderHandler(_ => JsonSerializer.Serialize(new
        {
            MediaContainer = new { size = 1, librarySectionID = 1, Metadata = new[] { movie } }
        }));
        using var client = new HttpClient(handler);
        var connector = new PlexConnector(new PlatformHttp(client, new PlainSecrets()), new PlexUserDirectoryClient(client, new PlainSecrets()),
            NullLogger<PlexConnector>.Instance, FakeExceptionDiagnostics.Instance);
        var connection = new Connection { Id = "p", Kind = ProviderKind.Plex, BaseUrl = "http://provider.test" };
        var item = new SourceItem { ExternalId = "42", Kind = MediaKind.Movie, LibraryId = "1" };
        var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => connector.ReadForDeletionAsync(connection, item, default));
        Assert.AreEqual(409, error.StatusCode);
        Assert.AreEqual(HttpMethod.Get, handler.Requests.Single().Method);
    }
}
