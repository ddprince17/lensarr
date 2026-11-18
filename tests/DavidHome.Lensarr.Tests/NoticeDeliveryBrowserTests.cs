using System.Diagnostics;
using System.Text.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
[DoNotParallelize]
public sealed class NoticeDeliveryBrowserTests
{
    public TestContext TestContext { get; set; } = null!;

    [DataTestMethod]
    [DataRow(1440)]
    [DataRow(320)]
    [DataRow(390)]
    public async Task NamedAcceptanceAndExplicitFailedOnlyRetryUseRealApiWithoutPageReload(int width)
    {
        if (Environment.GetEnvironmentVariable("LENSARR_BROWSER_TESTS") != "1" && TestContext.Properties["BrowserTests"]?.ToString() != "true")
        {
            Assert.Inconclusive("Opt in with tests/browser.runsettings after building the frontend.");
        }
        await using var fixture = new PublicNoticeWebFixture();
        await fixture.StartAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture.Data, items: 1, recipientCount: 5);
        var missing = (await fixture.Data.Store.ReadAsync<Person>("recipient-4"))!;
        await fixture.Data.Store.WriteAsync(missing with { Name = "Visible missing email person", Email = null });
        var settings = (await fixture.Data.Store.ReadAsync<AppSettings>("settings"))!;
        await fixture.Data.Store.WriteAsync(settings with { ApplicationUrl = fixture.BaseUrl.TrimEnd('/') });
        using var queued = await fixture.PostAsync($"api/v1/reports/{batch.Id}/send", new { });
        queued.EnsureSuccessStatusCode();
        foreach (var delivery in await fixture.Data.Store.ReadAllAsync<ReportDelivery>())
        {
            if (delivery.PersonId is "first" or "second")
            {
                await fixture.Data.Store.WriteAsync(delivery with
                {
                    Status = delivery.PersonId == "first" ? DeliveryStatus.Failed : DeliveryStatus.Uncertain,
                    SmtpAttemptCount = 1,
                    SmtpAttemptedAt = fixture.Data.Now,
                    SmtpClaimId = "synthetic-known-attempt-" + delivery.PersonId,
                    SmtpStatusCode = delivery.PersonId == "first" ? 550 : null,
                    SmtpFailureReason = SmtpFailureReason.Recipient,
                    Error = delivery.PersonId == "first" ? "Recipient rejected before acceptance." : "Acceptance is uncertain."
                });
            }
        }
        var start = new ProcessStartInfo("node")
        {
            WorkingDirectory = fixture.Root,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add("tests/browser/notice-delivery.cjs");
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { origin = fixture.BaseUrl.TrimEnd('/'), width }));
        process.StandardInput.Close();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(90));
        TestContext.WriteLine(await output);
        TestContext.WriteLine(await error);
        Assert.AreEqual(0, process.ExitCode, "The authenticated current-plan delivery browser flow must pass.");
        var current = await fixture.Data.Store.ReadAllAsync<ReportDelivery>();
        Assert.AreEqual(DeliveryStatus.Queued, current.Single(delivery => delivery.PersonId == "first").Status);
        Assert.AreEqual(1, current.Single(delivery => delivery.PersonId == "first").SmtpAttemptCount);
        Assert.AreEqual(1, current.Single(delivery => delivery.PersonId == "first").SmtpCycleStartAttemptCount);
        Assert.AreEqual(DeliveryStatus.Uncertain, current.Single(delivery => delivery.PersonId == "second").Status);
        Assert.AreEqual(DeliveryStatus.Excluded, current.Single(delivery => delivery.PersonId == "recipient-4").Status);
        Assert.AreEqual(0, fixture.Data.Sender.Calls, "Status polling and queue confirmation must not submit SMTP themselves.");
    }
}
