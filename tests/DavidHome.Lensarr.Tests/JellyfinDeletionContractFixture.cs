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
    private readonly HttpClient client;
    internal Connection Connection { get; }
    internal SourceItem Captured { get; }
    internal JellyfinConnector Connector { get; }
    internal PlatformHttp Http { get; }
    internal List<string> Requests { get; } = [];
    internal string Membership { get; set; } = "present";
    internal string CurrentPath { get; set; } = "/fixture/movie.mkv";
    internal int UnrelatedItems { get; set; }
    internal bool WrongId { get; set; }
    internal bool DuplicateId { get; set; }
    internal bool MissingId { get; set; }

    internal JellyfinDeletionContractFixture(bool apiKey = true)
    {
        Connection = new()
        {
            Id = "jellyfin", Kind = ProviderKind.Jellyfin, Enabled = true, DeletionEnabled = true,
            BaseUrl = "https://fixture.invalid", SecretCiphertext = apiKey ? "fixture-api-key" : "fixture-user-token",
            LibraryIds = [LibraryId], ServerIdentity = "fixture-server"
        };
        Captured = new()
        {
            Id = "captured", ConnectionId = Connection.Id, ExternalId = ItemId, LibraryId = LibraryId,
            Kind = MediaKind.Movie, Title = "Fixture movie", Files = [new(CurrentPath, 123)], ProviderIds = new() { ["tmdb"] = "123" }
        };
        handler = new TestHttpHandler((request, _) =>
        {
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
                Assert.AreEqual(ItemId, query["ids"].ToString());
                Assert.AreEqual("false", query["enableUserData"].ToString());
                // IDs deliberately bypass ParentId, matching the contract pitfall. This is NOT membership proof.
                var rows = MissingId ? Array.Empty<object>() : DuplicateId ? new[] { Item(), Item() } : new[] { Item() };
                return Task.FromResult(Json(new { Items = rows, TotalRecordCount = rows.Length }));
            }
            Assert.AreEqual(LibraryId, query["parentId"].ToString());
            var all = Enumerable.Range(0, UnrelatedItems).Select(index => (object)new { Id = (1000 + index).ToString("x32"), Type = "Movie" }).ToList();
            if (Membership != "opposite")
            {
                all.Add(Item());
            }
            var start = int.Parse(query["startIndex"].ToString());
            var limit = int.Parse(query["limit"].ToString());
            return Task.FromResult(Json(new { Items = all.Skip(start).Take(limit).ToArray(), TotalRecordCount = all.Count }));
        });
        client = new HttpClient(handler);
        Http = new PlatformHttp(client, new PlainSecrets());
        Connector = new JellyfinConnector(Http, NullLogger<JellyfinConnector>.Instance, FakeExceptionDiagnostics.Instance);
    }

    private object Item() => new
    {
        Id = WrongId ? "44444444444444444444444444444444" : ItemId,
        Name = "Fixture movie", Type = "Movie", Path = CurrentPath,
        ParentId = Membership == "opposite" ? OtherLibraryId : LibraryId,
        ProviderIds = new { Tmdb = "123" }, Genres = new[] { "Drama" }, Tags = Array.Empty<string>(),
        MediaSources = new[] { new { Id = ItemId, Path = CurrentPath, Size = 123 } }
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
