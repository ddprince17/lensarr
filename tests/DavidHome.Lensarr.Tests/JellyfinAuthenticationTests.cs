using System.Net;
using System.Text;
using DavidHome.Lensarr.Integrations;
using DavidHome.Lensarr.Integrations.Jellyfin;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class JellyfinAuthenticationTests
{
    private const string MovieJson = """
        {"Id":"movie","Name":"Movie","Type":"Movie","Path":"/movies/movie.mkv",
         "UserData":{"PlayCount":3,"LastPlayedDate":"2026-10-01T10:00:00Z"}}
        """;

    [TestMethod]
    public async Task ApiKeySupportsSyncLiveSessionsAndDeletionWithoutLegacyAuthorization()
    {
        var requests = new List<string>();
        using var handler = new TestHttpHandler((request, ct) =>
        {
            // Model a server with legacy authorization disabled: its public endpoints cannot hide a rejected key.
            if (request.Headers.Authorization?.ToString() != "MediaBrowser Token=\"valid-api-key\"" ||
                request.Headers.Contains("X-Emby-Token") || request.Headers.Contains("X-Emby-Authorization") ||
                request.Headers.Contains("X-MediaBrowser-Token"))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
            }
            Assert.IsFalse(request.RequestUri!.Query.Contains("key", StringComparison.OrdinalIgnoreCase));
            Assert.IsTrue(request.RequestUri.AbsolutePath.StartsWith("/jellyfin/"));
            var path = request.RequestUri.AbsolutePath["/jellyfin/".Length..];
            requests.Add(request.Method + " " + path);
            if (request.Method == HttpMethod.Delete)
            {
                Assert.AreEqual("Items/movie", path);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            }
            var json = path switch
            {
                "System/Info" => """{"Id":"server","Version":"12.0.0"}""",
                "Library/VirtualFolders" => """[{"ItemId":"library","Name":"Movies","CollectionType":"movies"}]""",
                "Users" => """[{"Id":"user","Name":"Sam"}]""",
                "System/ActivityLog/Entries" => """{"Items":[],"TotalRecordCount":0}""",
                "Items" => "{\"Items\":[" + MovieJson + "],\"TotalRecordCount\":1}",
                "user_usage_stats/PlayActivity" => """[{"user_id":"user","user_usage":{"2026-10-01":1}}]""",
                "user_usage_stats/user/2026-10-01/GetItems" => """[{"RowId":"1","Id":"movie","Name":"Movie","Time":"10:00:00","Duration":3600}]""",
                "Sessions" => """[{"Id":"session","UserId":"user","NowPlayingItem":{"Id":"movie","Type":"Movie"},"PlayState":{"PositionTicks":10000000,"IsPaused":false}}]""",
                _ => throw new InvalidOperationException("Unexpected Jellyfin endpoint.")
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        });
        using var client = new HttpClient(handler, disposeHandler: false);
        var connector = new JellyfinConnector(new PlatformHttp(client, new PlainSecrets()), NullLogger<JellyfinConnector>.Instance, FakeExceptionDiagnostics.Instance);
        var connection = new Connection
        {
            Id = "jellyfin",
            Kind = ProviderKind.Jellyfin,
            BaseUrl = "https://jellyfin.test/jellyfin",
            SecretCiphertext = "valid-api-key"
        };

        var snapshot = await connector.ReadAsync(connection, null, default);
        var item = snapshot.Items.Single();
        Assert.AreEqual("server", snapshot.Probe!.ServerIdentity);
        Assert.AreEqual("Sam", snapshot.Users.Single().Name);
        Assert.AreEqual(3, snapshot.Counters.Single().PlayCount);
        Assert.AreEqual(3600d, snapshot.Events.Single().ActiveSeconds);
        Assert.AreEqual("movie", (await connector.ObserveAsync(connection, default)).Single().ExternalItemId);
        Assert.AreEqual("movie", (await connector.ReadForDeletionAsync(connection, item, default)).Items.Single().ExternalId);
        Assert.AreEqual(3, (await connector.ReadUsageForDeletionAsync(connection, item, [item], default)).Counters.Single().PlayCount);
        await connector.DeleteAsync(connection, item, default);

        Assert.IsTrue(requests.Contains("GET System/Info"));
        Assert.IsTrue(requests.Contains("GET Items"));
        Assert.IsTrue(requests.Contains("GET user_usage_stats/user/2026-10-01/GetItems"));
        Assert.AreEqual("DELETE Items/movie", requests.Last());
        Assert.IsFalse(client.DefaultRequestHeaders.Any());
    }

    [DataTestMethod]
    [DataRow("replacement-key", "Token=\"replacement-key\"")]
    [DataRow("quoted\", Token=\"other", "Token=\"quoted%22%2C%20Token%3D%22other\"")]
    public async Task EachRequestUsesItsCurrentKeyAsOneAuthorizationParameter(string nextKey, string expectedParameter)
    {
        var calls = 0;
        using var handler = new TestHttpHandler((request, ct) =>
        {
            Assert.AreEqual("MediaBrowser", request.Headers.Authorization!.Scheme);
            Assert.AreEqual(++calls == 1 ? "Token=\"first-key\"" : expectedParameter, request.Headers.Authorization.Parameter);
            Assert.AreEqual(1, request.Headers.GetValues("Authorization").Count());
            Assert.IsFalse(request.RequestUri!.Query.Contains("key", StringComparison.OrdinalIgnoreCase));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
        });
        using var client = new HttpClient(handler, disposeHandler: false);
        var http = new PlatformHttp(client, new PlainSecrets());
        var connection = new Connection { Kind = ProviderKind.Jellyfin, BaseUrl = "https://jellyfin.test", SecretCiphertext = "first-key" };
        using var first = await http.GetAsync(connection, "System/Info", default);
        using var second = await http.GetAsync(connection with
        {
            SecretCiphertext = nextKey
        }, "System/Info", default);

        Assert.AreEqual(2, calls);
        Assert.IsFalse(client.DefaultRequestHeaders.Any());
    }

    [TestMethod]
    public async Task RejectedApiKeysPreserveTheirStatusWithoutExposingSecretsOrRetryingLegacyAuthentication()
    {
        var calls = 0;
        using var handler = new TestHttpHandler((request, ct) =>
        {
            calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent("A server error containing private-key must not be exposed.")
            });
        });
        using var client = new HttpClient(handler, disposeHandler: false);
        var connector = new JellyfinConnector(new PlatformHttp(client, new PlainSecrets()), NullLogger<JellyfinConnector>.Instance, FakeExceptionDiagnostics.Instance);
        var connection = new Connection { Kind = ProviderKind.Jellyfin, BaseUrl = "https://jellyfin.test", SecretCiphertext = "private-key" };

        var error = await Assert.ThrowsExceptionAsync<PlatformResponseException>(() => connector.ProbeAsync(connection, default));

        Assert.AreEqual(HttpStatusCode.Unauthorized, error.ProviderStatusCode);
        Assert.IsFalse(error.Message.Contains("private-key"));
        Assert.IsFalse(error.Message.Contains("jellyfin.test"));
        Assert.AreEqual(1, calls);
    }

    [TestMethod]
    public async Task CleanupChecksExactMovieCountersEvenWhenOneUserCannotBrowseTheLibrary()
    {
        var lookups = new System.Collections.Concurrent.ConcurrentBag<string>();
        using var handler = new TestHttpHandler((request, _) =>
        {
            Assert.AreEqual(HttpMethod.Get, request.Method);
            string body;
            if (request.RequestUri!.AbsolutePath == "/Users")
            {
                body = """[{"Id":"owner"},{"Id":"restricted"}]""";
            }
            else
            {
                // A restricted account receives 404 from the per-user single-item route.
                Assert.AreEqual("/Items", request.RequestUri.AbsolutePath);
                var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(request.RequestUri.Query);
                Assert.AreEqual("movie", query["ids"].ToString());
                Assert.AreEqual("true", query["enableUserData"].ToString());
                Assert.IsFalse(query.ContainsKey("parentId"));
                var user = query["userId"].ToString();
                lookups.Add(user);
                var count = user == "restricted" ? 7 : 0;
                body = System.Text.Json.JsonSerializer.Serialize(new
                {
                    TotalRecordCount = 1,
                    Items = new[] { new { Id = "movie", Type = "Movie", UserData = new { PlayCount = count } } }
                });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        });
        using var client = new HttpClient(handler);
        var connector = new JellyfinConnector(new PlatformHttp(client, new PlainSecrets()), NullLogger<JellyfinConnector>.Instance, FakeExceptionDiagnostics.Instance);
        var connection = new Connection { Id = "j", Kind = ProviderKind.Jellyfin, BaseUrl = "https://jellyfin.test" };
        var movie = new SourceItem { ExternalId = "movie", Kind = MediaKind.Movie };
        var snapshot = await connector.ReadUsageForDeletionAsync(connection, movie, [movie], default);
        CollectionAssert.AreEquivalent(new[] { "owner", "restricted" }, lookups.ToArray());
        Assert.AreEqual(7, snapshot.Counters.Single(counter => counter.ExternalUserId == "restricted").PlayCount);
        Assert.AreEqual(0, snapshot.Counters.Single(counter => counter.ExternalUserId == "owner").PlayCount);
    }

    [DataTestMethod]
    [DataRow("empty")]
    [DataRow("wrong-id")]
    [DataRow("wrong-type")]
    [DataRow("missing-counter")]
    [DataRow("negative-counter")]
    [DataRow("wrong-counter")]
    [DataRow("wrong-date")]
    [DataRow("truncated")]
    public async Task CleanupRejectsUnverifiableMovieCounters(string mode)
    {
        using var handler = new RecordingProviderHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/Users")
            {
                return """[{"Id":"viewer"}]""";
            }
            if (mode == "empty")
            {
                return """{"Items":[],"TotalRecordCount":0}""";
            }
            var row = new
            {
                Id = mode == "wrong-id" ? "other" : "movie",
                Type = mode == "wrong-type" ? "Episode" : "Movie",
                UserData = new
                {
                    PlayCount = mode == "missing-counter" ? (int?)null : mode == "negative-counter" ? -1 : 0,
                    ItemId = mode == "wrong-counter" ? "other" : "movie",
                    LastPlayedDate = mode == "wrong-date" ? "unknown" : null
                }
            };
            return System.Text.Json.JsonSerializer.Serialize(new { Items = new[] { row }, TotalRecordCount = mode == "truncated" ? 2 : 1 });
        });
        using var client = new HttpClient(handler);
        var connector = new JellyfinConnector(new PlatformHttp(client, new PlainSecrets()), NullLogger<JellyfinConnector>.Instance, FakeExceptionDiagnostics.Instance);
        var connection = new Connection { Id = "j", Kind = ProviderKind.Jellyfin, BaseUrl = "https://jellyfin.test" };
        var movie = new SourceItem { ExternalId = "movie", Kind = MediaKind.Movie };
        await Assert.ThrowsExceptionAsync<ReportingException>(() => connector.ReadUsageForDeletionAsync(connection, movie, [movie], default));
        Assert.AreEqual(2, handler.Requests.Count);
        Assert.IsTrue(handler.Requests.All(request => request.Method == HttpMethod.Get));
    }
}
