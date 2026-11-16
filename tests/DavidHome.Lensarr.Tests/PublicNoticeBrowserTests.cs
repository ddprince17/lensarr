using System.Diagnostics;
using System.Net;
using System.Text.Json;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
[DoNotParallelize]
public sealed class PublicNoticeBrowserTests
{
    public TestContext TestContext { get; set; } = null!;

    [DataTestMethod]
    [DataRow(1440, 1000, "waiting-cancel")]
    [DataRow(390, 844, "waiting-cancel")]
    [DataRow(1440, 1000, "deadline")]
    [DataRow(390, 844, "deadline")]
    public async Task AnonymousPagedSearchWorksAndOpenedPagesClearOnCancellationOrActualWaitingDeadline(int width, int height, string mode)
    {
        RequireBrowser();
        await using var fixture = new PublicNoticeWebFixture();
        await fixture.StartAsync("/library");
        var (batch, token) = await fixture.QueueAsync(days: mode == "deadline" ? 0 : 2);
        await RunAsync(fixture, batch, token, 15, width, height, mode);
        Assert.AreEqual(0, fixture.Data.Sender.Calls);
        var current = (await fixture.Data.Store.ReadAsync<CleanupBatch>(batch.Id))!;
        Assert.AreEqual(BatchStatus.Waiting, current.Status, "Without the background worker, the canonical cancellation marker must revoke access before batch projection.");
        if (mode == "waiting-cancel")
        {
            Assert.AreEqual(batch.Revision, (await fixture.Data.Store.ReadAsync<CleanupCancellation>(batch.Id))!.Revision);
        }
    }

    [TestMethod]
    public async Task MaximumPlanPagesAndSearchMeetTheRenderedBudgetOnLargeUnrelatedInventory()
    {
        RequireBrowser();
        Assert.IsFalse(Debugger.IsAttached);
        await using var fixture = new PublicNoticeWebFixture();
        await fixture.StartAsync("/library");
        var (batch, token) = await fixture.QueueAsync(items: 200);
        await PublicNoticeLargeInventory.SeedAsync(fixture.Data);
        TestContext.WriteLine("Conditions: Release, no debugger, normal Identity/CSRF queue, fake sender/no scheduler, maximum legal 200-item plan; added 10000 unrelated titles/20000 sources/1000 people/30000 history events. Browser cold/full reload; server warmed by queueing; all browser timings end at painted usable results.");
        await RunAsync(fixture, batch, token, 200, 1440, 1000, "large");
        Assert.AreEqual(0, fixture.Data.Sender.Calls);
    }

    private void RequireBrowser()
    {
        if (Environment.GetEnvironmentVariable("LENSARR_BROWSER_TESTS") != "1" && TestContext.Properties["BrowserTests"]?.ToString() != "true")
        {
            Assert.Inconclusive("Opt in with BrowserTests after building frontend assets.");
        }
    }

    private async Task RunAsync(PublicNoticeWebFixture fixture, CleanupBatch batch, string token, int total, int width, int height, string mode)
    {
        var start = new ProcessStartInfo("node") { WorkingDirectory = fixture.Root, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("tests/browser/public-notice.cjs");
        start.Environment["LENSARR_TEST_URL"] = fixture.BaseUrl;
        start.Environment["LENSARR_PUBLIC_TOKEN"] = token;
        start.Environment["LENSARR_PUBLIC_BATCH"] = batch.Id;
        start.Environment["LENSARR_PUBLIC_TOTAL"] = total.ToString(System.Globalization.CultureInfo.InvariantCulture);
        start.Environment["LENSARR_PUBLIC_WIDTH"] = width.ToString(System.Globalization.CultureInfo.InvariantCulture);
        start.Environment["LENSARR_PUBLIC_HEIGHT"] = height.ToString(System.Globalization.CultureInfo.InvariantCulture);
        start.Environment["LENSARR_PUBLIC_MODE"] = mode;
        start.Environment["LENSARR_TEST_COOKIES"] = JsonSerializer.Serialize(fixture.Cookies.GetCookies(new Uri(fixture.BaseUrl)).Cast<Cookie>()
            .Select(cookie => new { name = cookie.Name, value = cookie.Value, url = fixture.BaseUrl, httpOnly = cookie.HttpOnly, secure = cookie.Secure }));
        using var browser = Process.Start(start)!;
        var stdout = browser.StandardOutput.ReadToEndAsync();
        var stderr = browser.StandardError.ReadToEndAsync();
        try
        {
            await browser.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(120));
        }
        finally
        {
            if (!browser.HasExited)
            {
                browser.Kill(true);
                await browser.WaitForExitAsync();
            }
            TestContext.WriteLine(Mask(await stdout, fixture, token));
            TestContext.WriteLine(Mask(await stderr, fixture, token));
        }
        Assert.AreEqual(0, browser.ExitCode, "Public notice browser assertions failed; sanitized diagnostics are in test output.");
    }

    private static string Mask(string text, PublicNoticeWebFixture fixture, string token)
    {
        text = text.Replace(token, "[private]", StringComparison.Ordinal);
        foreach (Cookie cookie in fixture.Cookies.GetCookies(new Uri(fixture.BaseUrl)))
        {
            text = text.Replace(cookie.Value, "[cookie]", StringComparison.Ordinal);
        }
        return text;
    }
}
