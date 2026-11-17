using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class NoticeRequestBaseTests
{
    [DataTestMethod]
    [DataRow(2, "")]
    [DataRow(15, "/lensarr")]
    public async Task QueueUsesEffectiveRequestBaseInBothAlternatives(int items, string prefix)
    {
        await using var fixture = new PublicNoticeWebFixture(configuredUrl: false);
        await fixture.StartAsync(prefix);
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture.Data, items, secondRecipient: false);
        using var response = await fixture.PostAsync($"api/v1/reports/{batch.Id}/send", new { });
        response.EnsureSuccessStatusCode();
        var delivery = (await fixture.Data.Store.ReadAllAsync<ReportDelivery>()).Single();
        var mail = fixture.Protection.ReadMail(delivery.NoticeContentCiphertext);
        var expected = fixture.BaseUrl.TrimEnd('/') + "/notice/#";
        StringAssert.Contains(mail.Html, expected);
        StringAssert.Contains(mail.Text, expected);
        Assert.IsFalse(mail.Html.Contains("/api/v1/reports/", StringComparison.Ordinal));
        Assert.IsNotNull(mail.KeepProof);
    }

    [TestMethod]
    public async Task SavedUrlTakesPrecedenceOverRequestBase()
    {
        await using var fixture = new PublicNoticeWebFixture(configuredUrl: false);
        await fixture.StartAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture.Data, 2, secondRecipient: false);
        var settings = (await fixture.Data.Store.ReadAsync<AppSettings>("settings"))!;
        settings.ApplicationUrl = "https://public.example.test:8443/mount";
        await fixture.Data.Store.WriteAsync(settings);
        using var response = await fixture.PostAsync($"api/v1/reports/{batch.Id}/send", new { });
        response.EnsureSuccessStatusCode();
        var delivery = (await fixture.Data.Store.ReadAllAsync<ReportDelivery>()).Single();
        StringAssert.Contains(fixture.Protection.ReadMail(delivery.NoticeContentCiphertext).Text, "https://public.example.test:8443/mount/notice/#");
    }
    [TestMethod]
    public async Task UntrustedForwardedHeadersDoNotAlterTheCapturedLink()
    {
        await using var fixture = new PublicNoticeWebFixture(configuredUrl: false);
        await fixture.StartAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture.Data, 2, secondRecipient: false);
        var session = await fixture.Admin.GetFromJsonAsync<JsonElement>("api/v1/auth/session");
        using var request = new HttpRequestMessage(HttpMethod.Post, $"api/v1/reports/{batch.Id}/send") { Content = JsonContent.Create(new { }) };
        request.Headers.Add("X-CSRF-TOKEN", session.GetProperty("csrf").GetString());
        request.Headers.Add("X-Forwarded-Host", "attacker.example.test");
        request.Headers.Add("X-Forwarded-Proto", "https");
        using var response = await fixture.Admin.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var delivery = (await fixture.Data.Store.ReadAllAsync<ReportDelivery>()).Single();
        var text = fixture.Protection.ReadMail(delivery.NoticeContentCiphertext).Text;
        StringAssert.Contains(text, fixture.BaseUrl.TrimEnd('/') + "/notice/#");
        Assert.IsFalse(text.Contains("attacker.example.test", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task MalformedHostDoesNotQueueAnyNotice()
    {
        await using var fixture = new PublicNoticeWebFixture(configuredUrl: false);
        await fixture.StartAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture.Data, 2, secondRecipient: false);
        var session = await fixture.Admin.GetFromJsonAsync<JsonElement>("api/v1/auth/session");
        using var request = new HttpRequestMessage(HttpMethod.Post, $"api/v1/reports/{batch.Id}/send") { Content = JsonContent.Create(new { }) };
        request.Headers.Add("X-CSRF-TOKEN", session.GetProperty("csrf").GetString());
        request.Headers.TryAddWithoutValidation("Host", "bad@host");
        using var response = await fixture.Admin.SendAsync(request);
        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.AreEqual(0, (await fixture.Data.Store.ReadAllAsync<ReportDelivery>()).Length);
    }

    [TestMethod]
    public async Task TrustedForwardedHttpsOriginIsCapturedWithoutTheQueueRoute()
    {
        await using var fixture = new PublicNoticeWebFixture(configuredUrl: false, trustedProxy: true);
        await fixture.StartAsync("/lensarr");
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture.Data, 2, secondRecipient: false);
        var session = await fixture.Admin.GetFromJsonAsync<JsonElement>("api/v1/auth/session");
        using var request = new HttpRequestMessage(HttpMethod.Post, $"api/v1/reports/{batch.Id}/send?ignored=1") { Content = JsonContent.Create(new { }) };
        request.Headers.Add("X-CSRF-TOKEN", session.GetProperty("csrf").GetString());
        request.Headers.Add("X-Forwarded-Host", "library.example.test:8443");
        request.Headers.Add("X-Forwarded-Proto", "https");
        using var response = await fixture.Admin.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var delivery = (await fixture.Data.Store.ReadAllAsync<ReportDelivery>()).Single();
        var mail = fixture.Protection.ReadMail(delivery.NoticeContentCiphertext);
        StringAssert.Contains(mail.Html, "https://library.example.test:8443/lensarr/notice/#");
        StringAssert.Contains(mail.Text, "https://library.example.test:8443/lensarr/notice/#");
        Assert.IsFalse(mail.Text.Contains("api/v1", StringComparison.Ordinal));
        Assert.IsFalse(mail.Text.Contains("ignored=1", StringComparison.Ordinal));
    }

}
