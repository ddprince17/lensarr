using System.Net;
using System.Text;
using System.Text.Json;
using DavidHome.Lensarr.Integrations;
using DavidHome.Lensarr.Integrations.Jellyfin;
using DavidHome.Lensarr.Models;
using Microsoft.AspNetCore.WebUtilities;

namespace DavidHome.Lensarr.Tests;

internal sealed class JellyfinDeletionContractFixture : IDisposable
{
    internal const string ItemId = "11111111111111111111111111111111";
    internal const string LibraryId = "22222222222222222222222222222222";
    internal const string OtherLibraryId = "33333333333333333333333333333333";
    private readonly TestHttpHandler handler;
    private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond;
    private readonly HttpClient client;
    internal Connection Connection { get; }
    internal SourceItem Captured { get; }
    internal JellyfinConnector Connector { get; }
    internal PlatformHttp Http { get; }
    internal List<string> Requests { get; } = [];
    internal string Membership { get; set; } = "present";
    internal string CurrentPath { get; set; } = "/fixture/movie.mkv";
    internal int UnrelatedItems { get; set; }
    internal bool SearchFindsItem { get; set; } = true;
    internal string CurrentName { get; set; } = "Fixture movie";
    internal bool SearchReturnsOtherItem { get; set; }
    internal bool IgnoreSearch { get; set; }
    internal bool SearchReturnsWrongType { get; set; }
    internal string? AdditionalItemId { get; set; }
    internal bool WrongId { get; set; }
    internal bool DuplicateId { get; set; }
    internal bool MissingId { get; set; }

    internal JellyfinDeletionContractFixture(bool apiKey = true)
    {
        Connection = new()
        {
            Id = "jellyfin",
            Kind = ProviderKind.Jellyfin,
            Enabled = true,
            DeletionEnabled = true,
            BaseUrl = "https://fixture.invalid",
            SecretCiphertext = apiKey ? "fixture-api-key" : "fixture-user-token",
            LibraryIds = [LibraryId],
            ServerIdentity = "fixture-server"
        };
        Captured = new()
        {
            Id = "captured",
            ConnectionId = Connection.Id,
            ExternalId = ItemId,
            LibraryId = LibraryId,
            Kind = MediaKind.Movie,
            Title = "Fixture movie",
            Files = [new(CurrentPath, 123)],
            ProviderIds = new() { ["tmdb"] = "123" }
        };
        respond = (request, _) =>
        {
            if (request.Headers.Authorization?.ToString() != "MediaBrowser Token=\"" + Connection.SecretCiphertext + "\"")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
            }
            Assert.AreEqual(HttpMethod.Get, request.Method, "Verification must never mutate a provider.");
            Requests.Add(request.RequestUri!.PathAndQuery);
            var query = QueryHelpers.ParseQuery(request.RequestUri.Query);
            var path = request.RequestUri.AbsolutePath;
            // Model the official user-scoped GET: an authenticated API key has no user identity.
            if (path == "/Items/" + ItemId)
            {
                return Task.FromResult(apiKey && !query.ContainsKey("userId")
                    ? new HttpResponseMessage(HttpStatusCode.BadRequest)
                    : Json(Item()));
            }
            if (path == "/Library/VirtualFolders")
            {
                var folders = Membership == "missing" ? Array.Empty<object>() : Membership == "ambiguous"
                    ? new object[] { new { ItemId = LibraryId }, new { ItemId = LibraryId } }
                    : new object[] { new { ItemId = LibraryId }, new { ItemId = OtherLibraryId } };
                return Task.FromResult(Json(folders));
            }
            Assert.AreEqual("/Items", path);
            Assert.IsFalse(query.ContainsKey("userId"), "Inventory does not impersonate an arbitrary user.");
            if (query.ContainsKey("ids"))
            {
                var requested = query["ids"].ToString();
                Assert.IsTrue(requested == ItemId || requested == AdditionalItemId);
                Assert.AreEqual("false", query["enableUserData"].ToString());
                // IDs deliberately bypass ParentId, matching the contract pitfall. This is NOT membership proof.
                var rows = MissingId ? Array.Empty<object>() : DuplicateId ? new[] { Item(requested), Item(requested) } : new[] { Item(requested) };
                return Task.FromResult(Json(new { Items = rows, TotalRecordCount = rows.Length }));
            }
            Assert.AreEqual(LibraryId, query["parentId"].ToString());
            if (query.ContainsKey("searchTerm") && !IgnoreSearch)
            {
                Assert.AreEqual("true", query["recursive"].ToString());
                Assert.IsFalse(query.ContainsKey("ids"));
                var second = query["searchTerm"].ToString() == "Second fixture movie";
                object[] found = Membership == "opposite" || !SearchFindsItem ? [] : SearchReturnsWrongType
                    ? [new { Id = ItemId, Type = "Episode" }]
                    : SearchReturnsOtherItem ? [new { Id = "55555555555555555555555555555555", Type = "Movie" }]
                    : [Item(second ? AdditionalItemId : ItemId)];
                return Task.FromResult(Json(new { Items = found, TotalRecordCount = found.Length }));
            }
            var all = Enumerable.Range(0, UnrelatedItems).Select(index => (object)new { Id = (1000 + index).ToString("x32"), Type = "Movie" }).ToList();
            if (Membership != "opposite")
            {
                all.Add(Item());
                if (AdditionalItemId is not null)
                {
                    all.Add(Item(AdditionalItemId));
                }
            }
            var start = int.Parse(query["startIndex"].ToString());
            var limit = int.Parse(query["limit"].ToString());
            return Task.FromResult(Json(new { Items = all.Skip(start).Take(limit).ToArray(), TotalRecordCount = all.Count }));
        };
        handler = new TestHttpHandler(respond);
        client = new HttpClient(handler);
        Http = new PlatformHttp(client, new PlainSecrets());
        Connector = new JellyfinConnector(Http, NullLogger<JellyfinConnector>.Instance, FakeExceptionDiagnostics.Instance);
    }

    internal Task<HttpResponseMessage> RespondAsync(HttpRequestMessage request, CancellationToken ct) => respond(request, ct);

    private object Item(string? requested = null) => new
    {
        Id = WrongId ? "44444444444444444444444444444444" : requested ?? ItemId,
        Name = AdditionalItemId is not null && requested == AdditionalItemId ? "Second fixture movie" : CurrentName,
        Type = "Movie",
        Path = AdditionalItemId is not null && requested == AdditionalItemId ? "/fixture/second.mkv" : CurrentPath,
        ParentId = Membership == "opposite" ? OtherLibraryId : LibraryId,
        ProviderIds = new { Tmdb = AdditionalItemId is not null && requested == AdditionalItemId ? "456" : "123" },
        Genres = new[] { "Drama" },
        Tags = Array.Empty<string>(),
        MediaSources = new[] { new { Id = requested ?? ItemId, Path = AdditionalItemId is not null && requested == AdditionalItemId ? "/fixture/second.mkv" : CurrentPath, Size = 123 } }
    };

    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json")
    };

    public void Dispose()
    {
        client.Dispose();
        handler.Dispose();
    }
}
