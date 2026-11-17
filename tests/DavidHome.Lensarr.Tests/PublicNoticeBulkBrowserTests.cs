using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
[DoNotParallelize]
public sealed class PublicNoticeBulkBrowserTests
{
    public TestContext TestContext { get; set; } = null!;

    [DataTestMethod]
    [DataRow(320)]
    [DataRow(390)]
    public async Task EmailLinkCanRequestTwentyFiveAcrossPagesAndPreserveReadOnMutationFailure(int width)
    {
        if (Environment.GetEnvironmentVariable("LENSARR_BROWSER_TESTS") != "1" && TestContext.Properties["BrowserTests"]?.ToString() != "true")
        {
            Assert.Inconclusive("Opt in with tests/browser.runsettings after building the frontend.");
        }
        await using var fixture = new PublicNoticeWebFixture();
        await fixture.StartAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture.Data, 100, 2, false);
        await NoticeRequestFixture.SeedAsync(fixture.Data, 50, 100);
        using var queued = await fixture.PostAsync($"api/v1/reports/{batch.Id}/send", new { });
        queued.EnsureSuccessStatusCode();
        var delivery = (await fixture.Data.Store.ReadAllAsync<ReportDelivery>()).Single();
        var mail = fixture.Protection.ReadMail(delivery.NoticeContentCiphertext);
        using var publicClient = fixture.PublicClient();
        using var existing = new HttpRequestMessage(HttpMethod.Post, "notice/keep-requests/bulk")
        {
            Content = JsonContent.Create(new { positions = new[] { 0, 1 }, reason = "" })
        };
        existing.Headers.Authorization = new("Bearer", mail.Token);
        existing.Headers.Add("X-Notice-Keep-Proof", mail.KeepProof);
        existing.Headers.Add("Origin", new Uri(fixture.BaseUrl).GetLeftPart(UriPartial.Authority));
        using var existingResponse = await publicClient.SendAsync(existing);
        existingResponse.EnsureSuccessStatusCode();
        var initial = await fixture.Data.Store.ReadAllAsync<KeepRequest>();
        using var accepted = await fixture.PostAsync($"api/v1/keep-requests/{initial[0].Id}/decision", new { decision = "accepted", expectedVersion = 0, expectedPlanRevision = batch.Revision });
        accepted.EnsureSuccessStatusCode();
        using var declined = await fixture.PostAsync($"api/v1/keep-requests/{initial[1].Id}/decision", new { decision = "declined", expectedVersion = 0, expectedPlanRevision = batch.Revision });
        declined.EnsureSuccessStatusCode();
        var start = new ProcessStartInfo("node")
        {
            WorkingDirectory = fixture.Root,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add("tests/browser/notice-bulk-keep.cjs");
        using var browser = Process.Start(start)!;
        var output = browser.StandardOutput.ReadToEndAsync();
        var error = browser.StandardError.ReadToEndAsync();
        await browser.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { html = mail.Html, width }));
        browser.StandardInput.Close();
        await browser.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(90));
        TestContext.WriteLine(await output);
        TestContext.WriteLine(await error);
        Assert.AreEqual(0, browser.ExitCode, "The synthetic bulk notice flow must pass without exposing proofs.");
        var requests = await fixture.Data.Store.ReadAllAsync<KeepRequest>();
        Assert.AreEqual(27, requests.Length);
        Assert.AreEqual(25, requests.Count(request => request.PersonId == "first" && request.Status == "pending" && request.Reason == "Shared reason <script>literal</script>"));
        Assert.AreEqual(1, requests.Count(request => request.Status == "accepted"));
        Assert.AreEqual(1, requests.Count(request => request.Status == "declined"));
        var adminRows = await fixture.Admin.GetFromJsonAsync<JsonElement>("api/v1/keep-requests?pageSize=48");
        Assert.AreEqual(27, adminRows.GetProperty("items").GetArrayLength());
        Assert.AreEqual(0, fixture.Data.Sender.Calls);
    }
    [TestMethod]
    public async Task SelectionStopsAtOneHundredAndCanBeClearedWithoutWriting()
    {
        if (Environment.GetEnvironmentVariable("LENSARR_BROWSER_TESTS") != "1" && TestContext.Properties["BrowserTests"]?.ToString() != "true")
        {
            Assert.Inconclusive("Opt in with tests/browser.runsettings after building the frontend.");
        }
        await using var fixture = new PublicNoticeWebFixture();
        await fixture.StartAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture.Data, 102, 2, false);
        using var queued = await fixture.PostAsync($"api/v1/reports/{batch.Id}/send", new { });
        queued.EnsureSuccessStatusCode();
        var delivery = (await fixture.Data.Store.ReadAllAsync<ReportDelivery>()).Single();
        var mail = fixture.Protection.ReadMail(delivery.NoticeContentCiphertext);
        var start = new ProcessStartInfo("node")
        {
            WorkingDirectory = fixture.Root,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add("tests/browser/notice-bulk-keep.cjs");
        using var browser = Process.Start(start)!;
        var output = browser.StandardOutput.ReadToEndAsync();
        var error = browser.StandardError.ReadToEndAsync();
        await browser.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { html = mail.Html, width = 390, limit = true }));
        browser.StandardInput.Close();
        await browser.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(90));
        TestContext.WriteLine(await output);
        TestContext.WriteLine(await error);
        Assert.AreEqual(0, browser.ExitCode);
        Assert.AreEqual(0, (await fixture.Data.Store.ReadAllAsync<KeepRequest>()).Length);
    }

}
