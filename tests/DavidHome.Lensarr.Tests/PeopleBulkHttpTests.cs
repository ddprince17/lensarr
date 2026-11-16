using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class PeopleBulkHttpTests
{
    [TestMethod]
    public async Task BulkUpdatesOnlyRequestedFieldsAndRejectsStaleSelectionAtomically()
    {
        await using var app = new StartupApplicationFixture();
        await app.SeedAsync(store => store.WriteManyAsync(new[]
        {
            new Person { Id = "one", Name = "One", Email = "one@example.test", LibraryAccessConfirmed = true, ReportEnabled = true },
            new Person { Id = "two", Name = "Two", LibraryAccessConfirmed = false, ReportEnabled = true },
            new Person { Id = "merged", Name = "Old", MergedIntoId = "one" }
        }));
        await MediaHistoryHttpTests.StartAsync(app);
        await MediaHistoryHttpTests.SignInAsync(app, "bulk-admin", null, true);
        var session = await app.Client.GetFromJsonAsync<JsonElement>("/api/v1/auth/session");
        var csrf = session.GetProperty("csrf").GetString();
        using var bad = new HttpRequestMessage(HttpMethod.Patch, "/api/v1/people/bulk")
        {
            Content = JsonContent.Create(new { ids = new[] { "one", "merged" }, reportEnabled = false })
        };
        bad.Headers.Add("X-CSRF-TOKEN", csrf);
        using var rejected = await app.Client.SendAsync(bad);
        Assert.AreEqual(HttpStatusCode.Conflict, rejected.StatusCode);
        Assert.IsTrue((await app.Store.ReadAsync<Person>("one"))!.ReportEnabled);
        using var request = new HttpRequestMessage(HttpMethod.Patch, "/api/v1/people/bulk")
        {
            Content = JsonContent.Create(new { ids = new[] { "one", "two", "one" }, reportEnabled = false })
        };
        request.Headers.Add("X-CSRF-TOKEN", csrf);
        using var response = await app.Client.SendAsync(request);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
        var result = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.AreEqual(2, result.GetProperty("changed").GetInt32());
        var one = (await app.Store.ReadAsync<Person>("one"))!;
        Assert.IsFalse(one.ReportEnabled);
        Assert.IsTrue(one.LibraryAccessConfirmed);
        Assert.AreEqual("one@example.test", one.Email);
        Assert.IsFalse((await app.Store.ReadAsync<Person>("two"))!.LibraryAccessConfirmed);
    }

    [TestMethod]
    public async Task BulkRequiresAdminCsrfAndValidInput()
    {
        await using var app = new StartupApplicationFixture();
        await app.SeedAsync(store => store.WriteAsync(new Person { Id = "one", Name = "One" }));
        await MediaHistoryHttpTests.StartAsync(app);
        var body = new { ids = new[] { "one" }, reportEnabled = true };
        using (var anonymous = await app.Client.PatchAsJsonAsync("/api/v1/people/bulk", body))
        {
            Assert.IsTrue(anonymous.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Redirect);
        }
        await MediaHistoryHttpTests.SignInAsync(app, "bulk-viewer", "one", false);
        using (var viewer = await app.Client.PatchAsJsonAsync("/api/v1/people/bulk", body))
        {
            Assert.AreEqual(HttpStatusCode.Forbidden, viewer.StatusCode);
        }
        await MediaHistoryHttpTests.SignInAsync(app, "bulk-admin", null, true);
        using (var missingCsrf = await app.Client.PatchAsJsonAsync("/api/v1/people/bulk", body))
        {
            Assert.AreEqual(HttpStatusCode.BadRequest, missingCsrf.StatusCode);
        }
        var session = await app.Client.GetFromJsonAsync<JsonElement>("/api/v1/auth/session");
        using var invalid = new HttpRequestMessage(HttpMethod.Patch, "/api/v1/people/bulk")
        {
            Content = JsonContent.Create(new { ids = new[] { "one" } })
        };
        invalid.Headers.Add("X-CSRF-TOKEN", session.GetProperty("csrf").GetString());
        using var response = await app.Client.SendAsync(invalid);
        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.IsFalse((await app.Store.ReadAsync<Person>("one"))!.ReportEnabled);
    }
    [TestMethod]
    public async Task IndependentChoicesNoOpAndInvalidSelectionsPreserveOtherFields()
    {
        await using var app = new StartupApplicationFixture { RunBackgroundOperations = false };
        await app.SeedAsync(store => store.WriteManyAsync(new[]
        {
            new Person { Id = "one", Name = "One", Email = "one@example.test", NameOverridden = true, AllowedLibraryIds = ["plex:library"] },
            new Person { Id = "two", Name = "Two", LibraryAccessConfirmed = true }
        }));
        await MediaHistoryHttpTests.StartAsync(app);
        await MediaHistoryHttpTests.SignInAsync(app, "bulk-admin", null, true);
        var session = await app.Client.GetFromJsonAsync<JsonElement>("/api/v1/auth/session");
        app.Client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", session.GetProperty("csrf").GetString());
        foreach (var ids in new[] { Array.Empty<string>(), new[] { "one", " " }, new[] { "one", "unknown" }, Enumerable.Repeat("one", 201).ToArray() })
        {
            using var rejected = await app.Client.PatchAsJsonAsync("/api/v1/people/bulk", new { ids, reportEnabled = true });
            Assert.AreEqual(ids.Contains("unknown") ? HttpStatusCode.Conflict : HttpStatusCode.BadRequest, rejected.StatusCode);
            Assert.IsFalse((await app.Store.ReadAsync<Person>("one"))!.ReportEnabled);
        }
        using (var access = await app.Client.PatchAsJsonAsync("/api/v1/people/bulk", new { ids = new[] { "one", "two", "one" }, libraryAccessConfirmed = true }))
        {
            Assert.AreEqual(HttpStatusCode.OK, access.StatusCode);
            var result = await access.Content.ReadFromJsonAsync<JsonElement>();
            Assert.AreEqual(1, result.GetProperty("changed").GetInt32());
            Assert.AreEqual(1, result.GetProperty("unchanged").GetInt32());
        }
        var writes = app.Store.Writes;
        using (var noOp = await app.Client.PatchAsJsonAsync("/api/v1/people/bulk", new { ids = new[] { "one", "two" }, libraryAccessConfirmed = true }))
        {
            Assert.AreEqual(HttpStatusCode.OK, noOp.StatusCode);
            Assert.AreEqual(0, (await noOp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("changed").GetInt32());
        }
        Assert.AreEqual(writes, app.Store.Writes, "No-op must not commit or audit.");
        using (var both = await app.Client.PatchAsJsonAsync("/api/v1/people/bulk", new { ids = new[] { "one" }, libraryAccessConfirmed = false, reportEnabled = true }))
        {
            Assert.AreEqual(HttpStatusCode.OK, both.StatusCode);
        }
        var one = (await app.Store.ReadAsync<Person>("one"))!;
        Assert.IsFalse(one.LibraryAccessConfirmed);
        Assert.IsTrue(one.ReportEnabled);
        Assert.AreEqual("One", one.Name);
        Assert.AreEqual("one@example.test", one.Email);
        Assert.IsTrue(one.NameOverridden);
        CollectionAssert.AreEqual(new[] { "plex:library" }, one.AllowedLibraryIds);
        Assert.AreEqual(0, app.Sender.Calls);

    }

}
