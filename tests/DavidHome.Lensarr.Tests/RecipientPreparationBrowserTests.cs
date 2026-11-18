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
    public async Task SummaryQueuesEligibleAndExplicitlyResolvesHeldRecipient(int width)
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
        await browser.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { origin = fixture.BaseUrl.TrimEnd('/'), width }));
        browser.StandardInput.Close();
        await browser.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(90));
        TestContext.WriteLine(await output);
        TestContext.WriteLine(await error);
        Assert.AreEqual(0, browser.ExitCode);
        var deliveries = await fixture.Data.Store.ReadAllAsync<ReportDelivery>();
        Assert.AreEqual(97, deliveries.Count(delivery => delivery.Status == DeliveryStatus.Queued));
        Assert.AreEqual(2, deliveries.Count(delivery => delivery.Status == DeliveryStatus.Excluded));
        Assert.AreEqual(0, fixture.Data.Sender.Calls);
    }
}
