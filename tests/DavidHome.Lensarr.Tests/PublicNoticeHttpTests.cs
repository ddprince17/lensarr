using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
[DoNotParallelize]
public sealed class PublicNoticeHttpTests
{
    [TestMethod]
    public async Task NormalAuthenticatedQueueProducesAnonymousBoundedPrivateReadsWithoutMutationAuthority()
    {
        await using var fixture = new PublicNoticeWebFixture();
        await fixture.StartAsync("/library");
        var (batch, token) = await fixture.QueueAsync();
        using var client = fixture.PublicClient();
        using var request = PublicNoticeWebFixture.Read("notice/items?personId=second&batchId=other&pageSize=4", token);
        using var response = await client.SendAsync(request);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        var page = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.AreEqual(15, page.GetProperty("total").GetInt32());
        Assert.AreEqual(4, page.GetProperty("items").GetArrayLength());
        Assert.IsFalse(page.TryGetProperty("personId", out _));
        Assert.IsFalse(page.TryGetProperty("batchId", out _));
        Assert.IsFalse(page.GetProperty("items")[0].TryGetProperty("itemKey", out _));
        Assert.IsTrue(response.Headers.CacheControl!.Private && response.Headers.CacheControl.NoStore);
        Assert.AreEqual("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
        Assert.AreEqual("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.IsTrue(response.Headers.GetValues("X-Robots-Tag").Single().Contains("noindex", StringComparison.Ordinal));
        Assert.IsFalse(response.Headers.Contains("Set-Cookie"));
        using var missing = await client.GetAsync("notice/items");
        using var malformedRequest = PublicNoticeWebFixture.Read("notice/items", new string('A', 43));
        using var malformed = await client.SendAsync(malformedRequest);
        Assert.AreEqual(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, malformed.StatusCode);
        var grantsBefore = (await fixture.Data.Store.ReadAllAsync<PublicNoticeGrant>()).Length;
        using var mutation = new HttpRequestMessage(HttpMethod.Post, $"api/v1/reports/{batch.Id}/send");
        mutation.Headers.Authorization = new("Bearer", token);
        using var denied = await client.SendAsync(mutation);
        Assert.IsTrue(denied.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);
        using var publicMutation = new HttpRequestMessage(HttpMethod.Post, "notice/items");
        publicMutation.Headers.Authorization = new("Bearer", token);
        using var rejected = await client.SendAsync(publicMutation);
        Assert.IsFalse(rejected.IsSuccessStatusCode);
        Assert.AreEqual(grantsBefore, (await fixture.Data.Store.ReadAllAsync<PublicNoticeGrant>()).Length);
        Assert.AreEqual(0, fixture.Data.Sender.Calls);
        using var shell = await client.GetAsync("notice/");
        Assert.AreEqual(HttpStatusCode.OK, shell.StatusCode);
        var html = await shell.Content.ReadAsStringAsync();
        Assert.IsTrue(html.Contains("../dist/notice.", StringComparison.Ordinal));
        Assert.IsFalse(html.Contains("lensarr-app", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task PublicReadsIgnoreEvenValidIdentityCookiesWhenIdentityStorageIsUnavailable()
    {
        await using var fixture = new PublicNoticeWebFixture();
        await fixture.StartAsync();
        var (_, token) = await fixture.QueueAsync();
        var cookie = fixture.Cookies.GetCookieHeader(new Uri(fixture.BaseUrl));
        SqliteConnection.ClearAllPools();
        File.WriteAllText(fixture.IdentityPath, "Not an identity database");
        using var client = fixture.PublicClient();
        using var request = PublicNoticeWebFixture.Read("notice/items", token);
        request.Headers.Add("Cookie", cookie);
        using var response = await client.SendAsync(request);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.IsFalse(response.Headers.Contains("Set-Cookie"));
        using var privateRequest = new HttpRequestMessage(HttpMethod.Get, "api/v1/auth/session");
        privateRequest.Headers.Add("Cookie", cookie);
        using var privateResponse = await client.SendAsync(privateRequest);
        Assert.IsFalse(privateResponse.IsSuccessStatusCode);
    }
    [TestMethod]
    public async Task StartupGateFailsClosedBeforePublicDataAccessAndPublicRequestsAreRateLimited()
    {
        await using var fixture = new PublicNoticeWebFixture();
        await fixture.StartAsync();
        var (_, token) = await fixture.QueueAsync();
        using var client = fixture.PublicClient();
        var limited = false;
        for (var index = 0; index < 125; index++)
        {
            using var request = PublicNoticeWebFixture.Read("notice/items", new string('A', 43));
            using var response = await client.SendAsync(request);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                limited = true;
                break;
            }
        }
        Assert.IsTrue(limited);
        fixture.Startup.Begin("reporting", 1);
        using var unavailableRequest = PublicNoticeWebFixture.Read("notice/items", token);
        using var unavailable = await client.SendAsync(unavailableRequest);
        Assert.AreEqual(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
        Assert.IsTrue(unavailable.Headers.CacheControl!.NoStore);
    }

}
