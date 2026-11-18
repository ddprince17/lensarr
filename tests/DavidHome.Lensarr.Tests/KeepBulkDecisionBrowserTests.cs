using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
[DoNotParallelize]
public sealed class KeepBulkDecisionBrowserTests
{
    public TestContext TestContext { get; set; } = null!;

    [DataTestMethod]
    [DataRow(1440)]
    [DataRow(390)]
    [DataRow(320)]
    public async Task PendingDecisionsAreSelectedAcrossPagesAndConflictsRequireAnExplicitRetry(int width)
    {
        if (Environment.GetEnvironmentVariable("LENSARR_BROWSER_TESTS") != "1" && TestContext.Properties["BrowserTests"]?.ToString() != "true")
        {
            Assert.Inconclusive("Opt in with tests/browser.runsettings after building the frontend.");
        }

        await using var fixture = new PublicNoticeWebFixture();
        await fixture.StartAsync();
        var (batch, _) = await fixture.QueueAsync(26);
        var delivery = (await fixture.Data.Store.ReadAllAsync<ReportDelivery>()).Single(
            item => item.BatchId == batch.Id && item.PersonId == "first");
        var mail = fixture.Protection.ReadMail(delivery.NoticeContentCiphertext);
        await fixture.Data.PublicKeeps.CreateBulkAsync(
            mail.Token!,
            mail.KeepProof!,
            [.. Enumerable.Range(0, 26)],
            "Please retain",
            default);

        var firstPage = await fixture.Admin.GetFromJsonAsync<CursorPage<KeepRequestRow>>(
            "api/v1/keep-requests?pageSize=24") ?? throw new AssertFailedException("The first keep-request page was missing.");
        if (!firstPage.HasMore || firstPage.NextCursor is null)
        {
            throw new AssertFailedException("The keep-request fixture did not produce a second page.");
        }
        var secondPage = await fixture.Admin.GetFromJsonAsync<CursorPage<KeepRequestRow>>(
            "api/v1/keep-requests?pageSize=24&cursor=" + Uri.EscapeDataString(firstPage.NextCursor)) ?? throw new AssertFailedException("The second keep-request page was missing.");
        var firstId = firstPage.Items[0].Id;
        var secondId = secondPage.Items[0].Id;

        var start = new ProcessStartInfo("node")
        {
            WorkingDirectory = fixture.Root,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add("tests/browser/keep-bulk-decisions.cjs");
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new
        {
            origin = fixture.BaseUrl.TrimEnd('/'),
            width,
            firstId,
            secondId,
            secondTitle = secondPage.Items[0].ItemTitle
        }));
        process.StandardInput.Close();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
        TestContext.WriteLine(await output);
        TestContext.WriteLine(await error);
        Assert.AreEqual(0, process.ExitCode);
        Assert.AreEqual("declined", (await fixture.Data.Store.ReadAsync<KeepRequest>(secondId))!.Status);
        Assert.AreEqual("pending", (await fixture.Data.Store.ReadAsync<KeepRequest>(firstId))!.Status);
        Assert.AreEqual(0, fixture.Data.Sender.Calls);
    }
}
