using System.Diagnostics;
using System.Text.Json;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
[DoNotParallelize]
public sealed class RecipientPreparationBrowserTests
{
    public TestContext TestContext { get; set; } = null!;

    [DataTestMethod]
    [DataRow(1440)]
    [DataRow(320)]
    [DataRow(390)]
    public async Task SummarySendsCurrentEligibleRecipientsAndShowsUnsafeRecipientsAsNotNotified(int width)
    {
        if (Environment.GetEnvironmentVariable("LENSARR_BROWSER_TESTS") != "1" && TestContext.Properties["BrowserTests"]?.ToString() != "true")
        {
            Assert.Inconclusive("Opt in with tests/browser.runsettings after building the frontend.");
        }
        await using var fixture = new PublicNoticeWebFixture();
        await fixture.StartAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture.Data, 2, recipientCount: 100);
        var first = (await fixture.Data.Store.ReadAsync<Person>("first"))!;
        var second = (await fixture.Data.Store.ReadAsync<Person>("second"))!;
        await fixture.Data.Store.WriteAsync(first with { LibraryAccessInvalidatedAt = batch.NoticesStartedAt!.Value.AddTicks(1) });
        await fixture.Data.Store.WriteAsync(second with { Email = null });
        var missing = (await fixture.Data.Store.ReadAsync<Person>("recipient-99"))!;
        await fixture.Data.Store.WriteAsync(missing with { MergedIntoId = "second" });
        await RunBrowserAsync(fixture, batch.Id, width);
        var deliveries = await fixture.Data.Store.ReadAllAsync<ReportDelivery>();
        Assert.AreEqual(98, deliveries.Count(delivery => delivery.Status == DeliveryStatus.Queued));
        Assert.AreEqual(2, deliveries.Count(delivery => delivery.Status == DeliveryStatus.Excluded));
        Assert.IsNotNull(deliveries.Single(delivery => delivery.PersonId == "first").CurrentNoticeScopeCapture);
        Assert.IsNull(deliveries.Single(delivery => delivery.PersonId == "recipient-99").PublicNoticeGrantId);
        Assert.AreEqual(0, fixture.Data.Sender.Calls);
    }

    [TestMethod]
    public async Task ConfigurationConflictClosesSummaryAndOffersSettingsWithoutReopeningRecipientReview()
    {
        if (Environment.GetEnvironmentVariable("LENSARR_BROWSER_TESTS") != "1" && TestContext.Properties["BrowserTests"]?.ToString() != "true")
        {
            Assert.Inconclusive("Opt in with tests/browser.runsettings after building the frontend.");
        }
        var renderer = new FakeReportRenderer();
        await using var fixture = new PublicNoticeWebFixture { RendererOverride = renderer };
        await fixture.StartAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture.Data, 1);
        renderer.BeforeRender = async () =>
        {
            var settings = (await fixture.Data.Store.ReadAsync<AppSettings>("settings"))!;
            await fixture.Data.Store.WriteAsync(settings with { ApplicationUrl = "https://changed.example.test" });
        };

        await RunBrowserAsync(fixture, batch.Id, 1440, configurationConflict: true);

        Assert.AreEqual(0, (await fixture.Data.Store.ReadAllAsync<ReportDelivery>()).Length);
        Assert.AreEqual(0, (await fixture.Data.Store.ReadAllAsync<PublicNoticeGrant>()).Length);
        Assert.AreEqual(0, (await fixture.Data.Store.ReadAllAsync<PublicNoticeItem>()).Length);
        Assert.IsFalse((await fixture.Data.Store.ReadAllAsync<AuditEntry>()).Any(entry => entry.Action == "reports.queued"));
        Assert.AreEqual(0, fixture.Data.Sender.Calls);
    }

    private async Task RunBrowserAsync(PublicNoticeWebFixture fixture, string batchId, int width, bool configurationConflict = false)
    {
        var start = new ProcessStartInfo("node")
        {
            WorkingDirectory = fixture.Root,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add("tests/browser/recipient-preparation.cjs");
        using var browser = Process.Start(start)!;
        var output = browser.StandardOutput.ReadToEndAsync();
        var error = browser.StandardError.ReadToEndAsync();
        await browser.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { origin = fixture.BaseUrl.TrimEnd('/'), batchId, width, configurationConflict }));
        browser.StandardInput.Close();
        await browser.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(90));
        TestContext.WriteLine(await output);
        TestContext.WriteLine(await error);
        Assert.AreEqual(0, browser.ExitCode);
    }
}
