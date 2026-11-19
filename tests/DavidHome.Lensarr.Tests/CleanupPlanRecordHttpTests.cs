using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class CleanupPlanRecordHttpTests
{
    [TestMethod]
    public async Task SummaryAndFrozenPagesAreAdministratorOnlyAndPlanBound()
    {
        await using var app = new PublicNoticeWebFixture();
        await app.StartAsync();
        await app.Data.Store.WriteAsync(CleanupPlanRecordsFixture.Batch());
        await app.Data.Store.WriteAsync(CleanupPlanRecordsFixture.Batch("other"));
        const string summaries = "api/v1/cleanup/batches?summaries=true";
        const string targets = "api/v1/cleanup/batches/frozen/targets?revision=3";
        using var anonymous = app.PublicClient();
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(summaries)).StatusCode);
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(targets)).StatusCode);
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var viewer = new ApplicationUser { UserName = "plan-viewer" };
            Assert.IsTrue((await users.CreateAsync(viewer, "isolated-viewer-password-123")).Succeeded);
            Assert.IsTrue((await users.AddToRoleAsync(viewer, ApplicationRoles.Viewer)).Succeeded);
        }
        using var viewerClient = new HttpClient(new HttpClientHandler { CookieContainer = new CookieContainer() }) { BaseAddress = new Uri(app.BaseUrl) };
        var session = await viewerClient.GetFromJsonAsync<JsonElement>("api/v1/auth/session");
        using var loginRequest = new HttpRequestMessage(HttpMethod.Post, "api/v1/auth/login")
        {
            Content = JsonContent.Create(new { username = "plan-viewer", password = "isolated-viewer-password-123" })
        };
        loginRequest.Headers.Add("X-CSRF-TOKEN", session.GetProperty("csrf").GetString());
        Assert.AreEqual(HttpStatusCode.OK, (await viewerClient.SendAsync(loginRequest)).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await viewerClient.GetAsync(summaries)).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await viewerClient.GetAsync(targets)).StatusCode);
        var headers = (await app.Admin.GetFromJsonAsync<CursorPage<CleanupPlanSummary>>(summaries, ModelJson.Options))!;
        Assert.IsTrue(headers.Items.All(plan => plan.TargetCount == 441 && plan.Targets.Count == 0));
        var page = (await app.Admin.GetFromJsonAsync<CursorPage<CleanupTarget>>(targets, ModelJson.Options))!;
        Assert.AreEqual(24, page.Items.Length);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await app.Admin.GetAsync("api/v1/cleanup/batches/other/targets?revision=3&cursor=" + Uri.EscapeDataString(page.NextCursor!))).StatusCode);
        Assert.AreEqual(HttpStatusCode.Conflict, (await app.Admin.GetAsync("api/v1/cleanup/batches/frozen/targets?revision=2")).StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await app.Admin.GetAsync(targets + "&pageSize=101")).StatusCode);
        var found = (await app.Admin.GetFromJsonAsync<CursorPage<CleanupTarget>>(targets + "&search=title%20440", ModelJson.Options))!;
        Assert.AreEqual("frozen-440", found.Items.Single().ItemKey);
        Assert.AreEqual(0, app.Data.Plex.Deletes);
        Assert.AreEqual(0, app.Data.Sender.Calls);
    }
}
