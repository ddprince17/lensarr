using System.Diagnostics;
using System.Text.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Extensions.DependencyInjection;

namespace DavidHome.Lensarr.Tests;

[TestClass]
[DoNotParallelize]
public sealed class PublicNoticeKeepBrowserTests
{
    public TestContext TestContext { get; set; } = null!;

    [DataTestMethod]
    [DataRow(2, 1440)]
    [DataRow(2, 320)]
    [DataRow(30, 390)]
    public async Task ActualEmailToAnonymousKeepToAdminReviewProtectsTheExactPlannedItem(int items, int width)
    {
        if (Environment.GetEnvironmentVariable("LENSARR_BROWSER_TESTS") != "1" && TestContext.Properties["BrowserTests"]?.ToString() != "true")
        {
            Assert.Inconclusive("Opt in with tests/browser.runsettings after building the frontend.");
        }
        await using var fixture = new PublicNoticeWebFixture();
        await fixture.StartAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture.Data, items, 2, false);
        if (items > 10)
        {
            await NoticeRequestFixture.SeedAsync(fixture.Data, 15, 30);
        }
        using var queued = await fixture.PostAsync($"api/v1/reports/{batch.Id}/send", new { });
        queued.EnsureSuccessStatusCode();
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ReportService>().SendQueuedAsync(default);
        }
        Assert.AreEqual(1, fixture.Data.Sender.Calls, "Only the isolated fake sender may be called.");
        var prepared = (await fixture.Data.Store.ReadAsync<CleanupBatch>(batch.Id))!;
        var mail = fixture.Protection.ReadMail(fixture.Data.Sender.Delivery!.NoticeContentCiphertext);
        var start = new ProcessStartInfo("node")
        {
            WorkingDirectory = fixture.Root,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add("tests/browser/notice-keep.cjs");
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { html = mail.Html, text = mail.Text, origin = fixture.BaseUrl.TrimEnd('/'), items, width }));
        process.StandardInput.Close();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(90));
        TestContext.WriteLine(await output);
        TestContext.WriteLine(await error);
        Assert.AreEqual(0, process.ExitCode, "The real email-to-keep browser flow must pass without exposing bearer values.");
        var keep = (await fixture.Data.Store.ReadAllAsync<KeepRequest>()).Single();
        Assert.AreEqual("pending", keep.Status);
        Assert.AreEqual("first", keep.PersonId);
        Assert.AreEqual(batch.Id, keep.BatchId);
        Assert.IsTrue(batch.Targets.Any(target => target.ItemKey == keep.ItemKey));
        var candidate = (await fixture.Data.Cleanup.PreviewSelectionsAsync(batch.Policy, [keep.ItemKey], default)).Single();
        Assert.IsTrue(candidate.Reasons.Contains("Pending keep request"));
        Assert.IsFalse(candidate.Eligible);
        var current = (await fixture.Data.Store.ReadAsync<CleanupBatch>(batch.Id))!;
        Assert.AreEqual(prepared.DeleteAfter, current.DeleteAfter);
        Assert.AreEqual(prepared.Revision, current.Revision);
        Assert.AreEqual(prepared.NoticesCompletedAt, current.NoticesCompletedAt);
        CollectionAssert.AreEqual(prepared.NoticeRecipientIds, current.NoticeRecipientIds);
        Assert.AreEqual(JsonSerializer.Serialize(prepared.Targets), JsonSerializer.Serialize(current.Targets));
        using var accepted = await fixture.PostAsync($"api/v1/keep-requests/{keep.Id}/decision", new { decision = "accepted", expectedVersion = keep.DecisionVersion, expectedPlanRevision = batch.Revision });
        accepted.EnsureSuccessStatusCode();
        Assert.AreEqual("accepted", (await fixture.Data.Store.ReadAsync<KeepRequest>(keep.Id))!.Status);
        Assert.IsTrue((await fixture.Data.Store.ReadAllAsync<Protection>()).Any(protection => protection.ItemKey == keep.ItemKey));
        Assert.AreEqual(1, fixture.Data.Sender.Calls);
    }
}
