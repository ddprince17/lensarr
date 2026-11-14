using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Core;
using Microsoft.Extensions.DependencyInjection;
using DavidHome.Lensarr.Storage.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class PersonUnlinkHttpTests
{
    [TestMethod]
    public async Task AdministratorDeleteAtomicallyDetachesOnlySelectedAccountAndRetainsPlayback()
    {
        await using var app = new StartupApplicationFixture();
        await MediaHistoryHttpTests.SeedAsync(app);
        await app.SeedAsync(store => store.WriteAsync(new ExternalUser
        {
            Id = "remaining",
            ConnectionId = "plex",
            ExternalId = "remaining",
            PersonId = "alice",
            Name = "Alice remaining"
        }));
        await MediaHistoryHttpTests.StartAsync(app);
        await MediaHistoryHttpTests.SignInAsync(app, "unlink-admin", null, true);
        var session = await app.Client.GetFromJsonAsync<JsonElement>("/api/v1/auth/session");
        using var request = new HttpRequestMessage(HttpMethod.Delete, "/api/v1/external-users/a/person?personId=alice");
        request.Headers.Add("X-CSRF-TOKEN", session.GetProperty("csrf").GetString());
        using var response = await app.Client.SendAsync(request);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
        var result = await response.Content.ReadFromJsonAsync<JsonElement>();
        var separate = result.GetProperty("personId").GetString()!;
        Assert.AreNotEqual("alice", separate);
        Assert.AreEqual(separate, (await app.Store.ReadAsync<ExternalUser>("a"))!.PersonId);
        Assert.AreEqual("alice", (await app.Store.ReadAsync<ExternalUser>("remaining"))!.PersonId);
        Assert.AreEqual(7, (await app.Store.ReadAllAsync<PlayEvent>()).Length);
        Assert.AreEqual(4, (await new SqliteReportingQueries(app.DatabasePath).ActivityAsync(separate, new())).Items.Length);
        Assert.AreEqual("account.unlinked", (await app.Store.ReadAllAsync<AuditEntry>()).Single().Action);
        var person = (await app.Store.ReadAsync<Person>(separate))!;
        Assert.IsFalse(person.LibraryAccessConfirmed);
        Assert.IsFalse(person.ReportEnabled);
        Assert.AreEqual(0, person.AllowedLibraryIds.Length);
        Assert.AreEqual(0, app.Plex.Deletes);
    }
    [TestMethod]
    public async Task AuthenticatedCsrfDeleteCompletesDuringProviderReadWhileUnauthorizedRequestsCannotUnlink()
    {
        await using var app = new StartupApplicationFixture();
        await MediaHistoryHttpTests.SeedAsync(app);
        await app.SeedAsync(store => store.WriteAsync(new ExternalUser
        {
            Id = "remaining",
            ConnectionId = "plex",
            ExternalId = "remaining",
            PersonId = "alice",
            Name = "Remaining account"
        }));
        await MediaHistoryHttpTests.StartAsync(app);
        const string route = "/api/v1/external-users/a/person?personId=alice";
        using (var anonymous = await app.Client.DeleteAsync(route))
        {
            Assert.IsTrue(anonymous.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Redirect);
        }
        await MediaHistoryHttpTests.SignInAsync(app, "unlink-viewer", "alice", false);
        using (var viewer = await app.Client.DeleteAsync(route))
        {
            Assert.AreEqual(HttpStatusCode.Forbidden, viewer.StatusCode);
        }
        await MediaHistoryHttpTests.SignInAsync(app, "unlink-admin", null, true);
        using (var missingCsrf = await app.Client.DeleteAsync(route))
        {
            Assert.AreEqual(HttpStatusCode.BadRequest, missingCsrf.StatusCode);
        }
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Plex.Read = async ct =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(ct);
            return new ConnectorSnapshot();
        };
        using var scope = app.Services.CreateScope();
        var import = scope.ServiceProvider.GetRequiredService<SyncService>().RefreshConnectionAsync("plex", "test", default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            var session = await app.Client.GetFromJsonAsync<JsonElement>("/api/v1/auth/session");
            using var request = new HttpRequestMessage(HttpMethod.Delete, route);
            request.Headers.Add("X-CSRF-TOKEN", session.GetProperty("csrf").GetString());
            using var response = await app.Client.SendAsync(request).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
            Assert.IsFalse(import.IsCompleted, "HTTP unlink must finish before the external provider barrier is released.");
            var result = await response.Content.ReadFromJsonAsync<JsonElement>();
            var separate = result.GetProperty("personId").GetString()!;
            release.TrySetResult();
            await import.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.AreEqual(separate, (await app.Store.ReadAsync<ExternalUser>("a"))!.PersonId);
            Assert.AreEqual(4, (await new SqliteReportingQueries(app.DatabasePath).ActivityAsync(separate, new())).Items.Length);
            Assert.AreEqual(7, (await app.Store.ReadAllAsync<PlayEvent>()).Length);
        }
        finally
        {
            release.TrySetResult();
        }
    }
}
