using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class CleanupPlanOwnershipHttpTests
{
    [TestMethod]
    public async Task CreationRejectsAllSelectedConflictsWithSafeAdministratorMetadataAndNoPartialDraft()
    {
        await using var app = new PublicNoticeWebFixture();
        await app.StartAsync();
        var scopes = await CleanupPlanOwnershipTests.ScopesAsync(app.Data, 2);
        var policy = new CleanupPolicy { IncludeNeverPlayed = true };
        using var first = await app.PostAsync("api/v1/cleanup/batches", new { name = "Existing plan", policy, itemKeys = new[] { scopes[0].Key } });
        Assert.AreEqual(HttpStatusCode.OK, first.StatusCode);
        var batch = (await first.Content.ReadFromJsonAsync<CleanupBatch>(ModelJson.Options))!;
        using var anonymous = app.PublicClient();
        using var denied = await anonymous.GetAsync("api/v1/cleanup/ownership/plans?itemKey=" + scopes[0].Key);
        Assert.AreEqual(HttpStatusCode.Unauthorized, denied.StatusCode);
        using var csrf = await app.Admin.PostAsJsonAsync("api/v1/cleanup/batches", new { name = "No token", policy, itemKeys = new[] { scopes[1].Key } });
        Assert.AreEqual(HttpStatusCode.BadRequest, csrf.StatusCode);
        using var preview = await app.PostAsync("api/v1/cleanup/selections/preview", new { policy, itemKeys = new[] { scopes[0].Key, scopes[1].Key } });
        Assert.AreEqual(HttpStatusCode.OK, preview.StatusCode);
        var rows = (await preview.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").EnumerateArray().ToArray();
        Assert.IsFalse(rows[0].GetProperty("eligible").GetBoolean());
        Assert.AreEqual(batch.Id, rows[0].GetProperty("activePlan").GetProperty("owningPlanId").GetString());
        Assert.IsTrue(rows[1].GetProperty("eligible").GetBoolean());
        using var rejected = await app.PostAsync("api/v1/cleanup/batches", new { name = "Conflicted", policy, itemKeys = scopes.Select(scope => scope.Key).ToArray() });
        Assert.AreEqual(HttpStatusCode.Conflict, rejected.StatusCode);
        var error = await rejected.Content.ReadFromJsonAsync<JsonElement>();
        var conflict = error.GetProperty("cleanupPlans").EnumerateArray().Single();
        Assert.AreEqual(batch.Id, conflict.GetProperty("owningPlanId").GetString());
        Assert.AreEqual(1, conflict.GetProperty("ownerCount").GetInt32());
        Assert.IsFalse(error.ToString().Contains("/movies/", StringComparison.Ordinal));
        Assert.AreEqual(1, (await app.Data.Store.ReadAllAsync<CleanupBatch>()).Length);
        Assert.AreEqual(1, (await app.Data.Store.ReadAllAsync<AuditEntry>()).Count(audit => audit.Action == "batch.created"));
        using var owners = await app.Admin.GetAsync("api/v1/cleanup/ownership/plans?itemKey=" + scopes[0].Key);
        Assert.AreEqual(HttpStatusCode.OK, owners.StatusCode);
        var page = (await owners.Content.ReadFromJsonAsync<CursorPage<CleanupPlanOwner>>())!;
        Assert.AreEqual(25, page.PageSize);
        Assert.AreEqual(batch.Id, page.Items.Single().PlanId);
        Assert.AreEqual(0, app.Data.Plex.Deletes);
    }

    [TestMethod]
    public async Task AdminDiscoveryProjectsFlattenedOwnershipAndPublicBrowsingDoesNotExposeIt()
    {
        await using var app = new PublicNoticeWebFixture();
        await app.StartAsync();
        var scopes = await CleanupPlanOwnershipTests.ScopesAsync(app.Data);
        await app.Data.Store.WriteAsync(CleanupPlanOwnershipTests.Batch("first", scopes));
        await app.Data.Store.WriteAsync(CleanupPlanOwnershipTests.Batch("second", scopes));
        const string route = "api/v1/tv/discover/preview?view=movies&showBlocked=true&pageSize=25";
        using var response = await app.PostAsync(route, new CleanupPolicy { IncludeNeverPlayed = true });
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        var row = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").EnumerateArray().Single();
        var prepared = row.GetProperty("preparedSelection");
        Assert.IsFalse(prepared.TryGetProperty("candidate", out _));
        Assert.IsFalse(prepared.GetProperty("eligible").GetBoolean());
        Assert.AreEqual(2, prepared.GetProperty("activePlan").GetProperty("ownerCount").GetInt32());
        Assert.AreEqual("first", prepared.GetProperty("activePlan").GetProperty("owningPlanId").GetString());
        using var anonymous = app.PublicClient();
        using var denied = await anonymous.PostAsJsonAsync(route, new CleanupPolicy());
        Assert.AreEqual(HttpStatusCode.Unauthorized, denied.StatusCode);
        using var ordinary = await app.Admin.GetAsync("api/v1/tv/discover?view=movies&pageSize=25");
        Assert.AreEqual(HttpStatusCode.OK, ordinary.StatusCode);
        var browse = await ordinary.Content.ReadAsStringAsync();
        Assert.IsFalse(browse.Contains("owningPlanId", StringComparison.Ordinal));
        Assert.IsFalse(browse.Contains("activePlan", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task NotReadyIndexShowsTruthfulBlockedCandidatesAndShortCreationConflict()
    {
        await using var app = new PublicNoticeWebFixture();
        await app.StartAsync();
        var scopes = await CleanupPlanOwnershipTests.ScopesAsync(app.Data);
        await using var connection = new SqliteConnection("Data Source=" + app.Data.DatabasePath);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE cleanup_plan_index SET ready=0 WHERE id=1";
        await command.ExecuteNonQueryAsync();
        var policy = new CleanupPolicy { IncludeNeverPlayed = true };
        using var preview = await app.PostAsync("api/v1/cleanup/selections/preview", new { policy, itemKeys = new[] { scopes[0].Key } });
        Assert.AreEqual(HttpStatusCode.OK, preview.StatusCode);
        var row = (await preview.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").EnumerateArray().Single();
        Assert.IsFalse(row.GetProperty("eligible").GetBoolean());
        Assert.IsFalse(row.GetProperty("activePlan").GetProperty("indexReady").GetBoolean());
        using var rejected = await app.PostAsync("api/v1/cleanup/batches", new { name = "Not ready", policy, itemKeys = new[] { scopes[0].Key } });
        Assert.AreEqual(HttpStatusCode.Conflict, rejected.StatusCode);
        Assert.AreEqual(0, (await app.Data.Store.ReadAllAsync<CleanupBatch>()).Length);
        Assert.AreEqual(0, app.Data.Plex.Deletes);
    }
}
