using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class LibraryAccessHttpTests
{
    [TestMethod]
    public async Task OwnerNativeAndCloudAliasesReturnValidAccessAndCatalogDtos()
    {
        await using var app = new StartupApplicationFixture { RunBackgroundOperations = false };
        await app.SeedAsync(async store =>
        {
            await SeedAsync(store);
            var owner = (await store.ReadAsync<ExternalUser>("plex-account"))!;
            await store.WriteAsync(owner with { ExternalId = "1", ProviderAccountId = "42" });
        });
        await MediaHistoryHttpTests.StartAsync(app);
        await MediaHistoryHttpTests.SignInAsync(app, "alias-admin", null, true);
        foreach (var route in new[] { "/api/v1/people/person/library-access", "/api/v1/people/libraries?personId=person" })
        {
            using var response = await app.Client.GetAsync(route);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            if (route.Contains("/person/library-access", StringComparison.Ordinal))
            {
                Assert.AreEqual("verified", body.GetProperty("status").GetString());
                Assert.AreEqual(2, body.GetProperty("sources").GetArrayLength());
                Assert.AreEqual(2, body.GetProperty("libraries").GetArrayLength());
            }
            else
            {
                Assert.AreEqual(2, body.GetProperty("items").GetArrayLength());
            }
        }
    }

    [TestMethod]
    public async Task KnownCatalogRevisionSaveAndBulkSyncedUseActualAdminCsrfRoutes()
    {
        await using var app = new StartupApplicationFixture { RunBackgroundOperations = false };
        await app.SeedAsync(store => SeedAsync(store));
        await MediaHistoryHttpTests.StartAsync(app);
        using (var anonymous = await app.Client.GetAsync("/api/v1/people/person/library-access"))
        {
            Assert.IsTrue(anonymous.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Redirect);
        }
        await MediaHistoryHttpTests.SignInAsync(app, "access-viewer", "person", false);
        using (var viewer = await app.Client.GetAsync("/api/v1/people/libraries"))
        {
            Assert.AreEqual(HttpStatusCode.Forbidden, viewer.StatusCode);
        }
        await MediaHistoryHttpTests.SignInAsync(app, "access-admin", null, true);
        var session = await app.Client.GetFromJsonAsync<JsonElement>("/api/v1/auth/session");
        var csrf = session.GetProperty("csrf").GetString()!;
        var access = await app.Client.GetFromJsonAsync<JsonElement>("/api/v1/people/person/library-access");
        Assert.AreEqual("automatic", access.GetProperty("mode").GetString());
        Assert.AreEqual("verified", access.GetProperty("status").GetString());
        Assert.AreEqual(2, access.GetProperty("libraryIds").GetArrayLength());
        var catalog = await app.Client.GetFromJsonAsync<JsonElement>("/api/v1/people/libraries?personId=person&search=Movies&pageSize=1");
        Assert.AreEqual(1, catalog.GetProperty("items").GetArrayLength());
        Assert.IsTrue(catalog.GetProperty("hasMore").GetBoolean());
        var next = catalog.GetProperty("nextCursor").GetString();
        var second = await app.Client.GetFromJsonAsync<JsonElement>("/api/v1/people/libraries?personId=person&search=Movies&pageSize=1&cursor=" + Uri.EscapeDataString(next!));
        Assert.IsFalse(second.GetProperty("hasMore").GetBoolean());
        Assert.AreNotEqual(catalog.GetProperty("items")[0].GetProperty("id").GetString(), second.GetProperty("items")[0].GetProperty("id").GetString());
        var revision = access.GetProperty("revision").GetString()!;
        var body = new { name = "Manual name", email = "saved@example.test", reportEnabled = true, libraryAccess = new { mode = "manual", libraryIds = Array.Empty<string>(), revision } };
        using (var missingCsrf = await app.Client.PutAsJsonAsync("/api/v1/people/person", body))
        {
            Assert.AreEqual(HttpStatusCode.BadRequest, missingCsrf.StatusCode);
        }
        using (var saved = await SendAsync(app, HttpMethod.Put, "/api/v1/people/person", body, csrf))
        {
            Assert.AreEqual(HttpStatusCode.OK, saved.StatusCode, await saved.Content.ReadAsStringAsync());
        }
        var person = (await app.Store.ReadAsync<Person>("person"))!;
        Assert.AreEqual(LibraryAccessMode.Manual, person.LibraryAccess!.Mode);
        Assert.AreEqual(0, person.AllowedLibraryIds.Length);
        Assert.IsTrue(person.ReportEnabled);
        using (var conflict = await SendAsync(app, HttpMethod.Put, "/api/v1/people/person", body, csrf))
        {
            Assert.AreEqual(HttpStatusCode.Conflict, conflict.StatusCode);
        }
        using (var bulk = await SendAsync(app, HttpMethod.Patch, "/api/v1/people/bulk", new { ids = new[] { "person" }, accessAction = "useSyncedAccess", reportEnabled = false }, csrf))
        {
            Assert.AreEqual(HttpStatusCode.OK, bulk.StatusCode, await bulk.Content.ReadAsStringAsync());
        }
        person = (await app.Store.ReadAsync<Person>("person"))!;
        Assert.AreEqual(LibraryAccessMode.Automatic, person.LibraryAccess!.Mode);
        CollectionAssert.AreEquivalent(new[] { "plex:movies", "jf:movies" }, person.AllowedLibraryIds);
        Assert.IsFalse(person.ReportEnabled);
        Assert.AreEqual("Manual name", person.Name);
        Assert.AreEqual("saved@example.test", person.Email);
        var current = await app.Client.GetFromJsonAsync<JsonElement>("/api/v1/people/person/library-access");
        using var invalid = await SendAsync(app, HttpMethod.Put, "/api/v1/people/person", new
        {
            name = "Must not save",
            reportEnabled = true,
            libraryAccess = new { mode = "manual", libraryIds = new[] { "invented:arbitrary" }, revision = current.GetProperty("revision").GetString() }
        }, csrf);
        Assert.AreEqual(HttpStatusCode.Conflict, invalid.StatusCode);
        Assert.AreEqual("Manual name", (await app.Store.ReadAsync<Person>("person"))!.Name);
    }

    internal static async Task SeedAsync(DavidHome.Lensarr.Contracts.IReportingStore store)
    {
        var now = DateTimeOffset.UtcNow;
        await store.WriteManyAsync(new[]
        {
            new Connection { Id = "plex", Name = "Home Plex", Kind = ProviderKind.Plex, ServerIdentity = "plex", Enabled = true },
            new Connection { Id = "jf", Name = "Family Jellyfin", Kind = ProviderKind.Jellyfin, ServerIdentity = "jf", Enabled = true }
        });
        await store.WriteAsync(new Person
        {
            Id = "person",
            Name = "Person",
            Email = "person@example.test",
            ReportEnabled = true,
            LibraryAccessConfirmed = true,
            LibraryAccess = new(),
            AllowedLibraryIds = ["plex:movies", "jf:movies"],
            LibraryGrants = [new("plex:movies", now.AddHours(24)), new("jf:movies", now.AddHours(24))]
        });
        await store.WriteManyAsync(new[] { "plex", "jf" }.Select(id => new ExternalUser { Id = id + "-account", ConnectionId = id, ExternalId = "7", PersonId = "person", Name = "Local" }));
        await store.WriteManyAsync(new[] { "plex", "jf" }.Select(id => new LibraryCatalog { Id = id, ServerIdentity = id, Libraries = [new("movies", "Movies", "movie")] }));
        await store.WriteManyAsync(new[] { "plex", "jf" }.Select(id => new AccountLibraryAccess
        {
            Id = id + "-account",
            ConnectionId = id,
            ExternalId = "7",
            ServerIdentity = id,
            Status = LibraryAccessStatus.Verified,
            Reason = LibraryAccessReason.None,
            LibraryIds = ["movies"],
            VerifiedAt = now,
            ObservedAt = now
        }));
    }

    private static Task<HttpResponseMessage> SendAsync(StartupApplicationFixture app, HttpMethod method, string path, object body, string csrf)
    {
        var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-CSRF-TOKEN", csrf);
        return app.Client.SendAsync(request);
    }
}
