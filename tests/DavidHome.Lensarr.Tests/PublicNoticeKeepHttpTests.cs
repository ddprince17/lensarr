using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class PublicNoticeKeepHttpTests
{
    [DataTestMethod]
    [DataRow("origin")]
    [DataRow("forgedHost")]
    [DataRow("missingOrigin")]
    [DataRow("crossSite")]
    [DataRow("missingProof")]
    [DataRow("wrongProof")]
    [DataRow("position")]
    [DataRow("longReason")]
    [DataRow("nullReason")]
    [DataRow("controlReason")]
    [DataRow("bodyIdentity")]
    public async Task PublicWritesNeedIndependentProofSameOriginAndBoundedTypedInput(string change)
    {
        await using var fixture = new PublicNoticeWebFixture();
        await fixture.StartAsync();
        var (batch, _) = await fixture.QueueAsync(items: 2);
        var mail = fixture.Protection.ReadMail((await fixture.Data.Store.ReadAllAsync<ReportDelivery>()).Single(delivery => delivery.PersonId == "first").NoticeContentCiphertext);
        using var client = fixture.PublicClient();
        using var request = Write(fixture, mail.Token!, mail.KeepProof!, change == "position" ? 99 : 0,
            change == "longReason" ? new string('x', 1001) : change == "controlReason" ? "bad\0reason" : change == "nullReason" ? null : "Please retain this feature");
        var expected = HttpStatusCode.BadRequest;
        switch (change)
        {
            case "origin":
                request.Headers.Remove("Origin");
                request.Headers.Add("Origin", "https://untrusted.example");
                expected = HttpStatusCode.Forbidden;
                break;
            case "forgedHost":
                request.Headers.Host = "untrusted.example";
                request.Headers.Remove("Origin");
                request.Headers.Add("Origin", "https://untrusted.example");
                expected = HttpStatusCode.Forbidden;
                break;
            case "missingOrigin":
                request.Headers.Remove("Origin");
                expected = HttpStatusCode.Forbidden;
                break;
            case "crossSite":
                request.Headers.Add("Sec-Fetch-Site", "cross-site");
                expected = HttpStatusCode.Forbidden;
                break;
            case "missingProof":
                request.Headers.Remove("X-Notice-Keep-Proof");
                request.Headers.Add("Cookie", fixture.Cookies.GetCookieHeader(new Uri(fixture.BaseUrl)));
                expected = HttpStatusCode.NotFound;
                break;
            case "wrongProof":
                request.Headers.Remove("X-Notice-Keep-Proof");
                request.Headers.Add("X-Notice-Keep-Proof", mail.Token);
                expected = HttpStatusCode.NotFound;
                break;
            case "position":
                expected = HttpStatusCode.NotFound;
                break;
            case "bodyIdentity":
                request.Content = JsonContent.Create(new { position = 0, reason = "Please retain", personId = "second" });
                break;
        }
        using var response = await client.SendAsync(request);
        Assert.AreEqual(expected, response.StatusCode);
        Assert.AreEqual(0, (await fixture.Data.Store.ReadAllAsync<KeepRequest>()).Length);
        Assert.AreEqual(batch.Revision, (await fixture.Data.Store.ReadAsync<CleanupBatch>(batch.Id))!.Revision);
        Assert.AreEqual(0, fixture.Data.Sender.Calls);
    }

    [TestMethod]
    public async Task GetHeadAndPrefetchNeverCreateRequestsAndPostReplaysAreRateBounded()
    {
        await using var fixture = new PublicNoticeWebFixture();
        await fixture.StartAsync();
        await fixture.QueueAsync(items: 2);
        var mail = fixture.Protection.ReadMail((await fixture.Data.Store.ReadAllAsync<ReportDelivery>()).Single(delivery => delivery.PersonId == "first").NoticeContentCiphertext);
        using var client = fixture.PublicClient();
        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Head })
        {
            using var request = new HttpRequestMessage(method, "notice/keep-requests/0");
            request.Headers.Authorization = new("Bearer", mail.Token);
            request.Headers.Add("X-Notice-Keep-Proof", mail.KeepProof);
            request.Headers.Add("Purpose", "prefetch");
            using var response = await client.SendAsync(request);
            Assert.IsFalse(response.StatusCode == HttpStatusCode.InternalServerError);
        }
        Assert.AreEqual(0, (await fixture.Data.Store.ReadAllAsync<KeepRequest>()).Length);
        for (var count = 0; count < 10; count++)
        {
            using var request = Write(fixture, mail.Token!, mail.KeepProof!, 0, "Keep this feature");
            using var response = await client.SendAsync(request);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            var result = await response.Content.ReadFromJsonAsync<PublicKeepRequestResult>();
            Assert.AreEqual(count > 0, result!.AlreadySubmitted);
        }
        using var limited = Write(fixture, mail.Token!, mail.KeepProof!, 0, "Keep this feature");
        using var denied = await client.SendAsync(limited);
        Assert.AreEqual(HttpStatusCode.TooManyRequests, denied.StatusCode);
        Assert.AreEqual(1, (await fixture.Data.Store.ReadAllAsync<KeepRequest>()).Length);
        Assert.AreEqual(1, (await fixture.Data.Store.ReadAllAsync<AuditEntry>()).Count(row => row.Action == "keep-request.created"));
        using var queue = await fixture.Admin.GetAsync("api/v1/keep-requests?pageSize=10");
        var body = await queue.Content.ReadFromJsonAsync<JsonElement>();
        Assert.AreEqual(1, body.GetProperty("items").GetArrayLength());
    }

    [TestMethod]
    public async Task TrustedCapturedOriginWorksBehindABackendHostAndIgnoresUnavailableIdentityStorage()
    {
        await using var fixture = new PublicNoticeWebFixture();
        await fixture.StartAsync();
        await fixture.QueueAsync(items: 2);
        var mail = fixture.Protection.ReadMail((await fixture.Data.Store.ReadAllAsync<ReportDelivery>()).Single(delivery => delivery.PersonId == "first").NoticeContentCiphertext);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.WriteAllText(fixture.IdentityPath, "Not an identity database");
        using var client = fixture.PublicClient();
        using var request = Write(fixture, mail.Token!, mail.KeepProof!, 0, "Please retain this feature");
        request.Headers.Host = "internal-backend.invalid";
        request.Headers.Add("Cookie", fixture.Cookies.GetCookieHeader(new Uri(fixture.BaseUrl)));
        using var response = await client.SendAsync(request);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.IsFalse(response.Headers.Contains("Set-Cookie"));
        Assert.AreEqual("first", (await fixture.Data.Store.ReadAllAsync<KeepRequest>()).Single().PersonId);
    }

    private static HttpRequestMessage Write(PublicNoticeWebFixture fixture, string token, string proof, int position, string? reason)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "notice/keep-requests") { Content = JsonContent.Create(new { position, reason }) };
        request.Headers.Authorization = new("Bearer", token);
        request.Headers.Add("X-Notice-Keep-Proof", proof);
        request.Headers.Add("Origin", new Uri(fixture.BaseUrl).GetLeftPart(UriPartial.Authority));
        return request;
    }
}
