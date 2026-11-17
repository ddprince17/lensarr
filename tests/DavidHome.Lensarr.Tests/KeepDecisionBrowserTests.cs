using System.Diagnostics;
using System.Text.Json;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
[DoNotParallelize]
public sealed class KeepDecisionBrowserTests
{
    public TestContext TestContext { get; set; } = null!;

    [DataTestMethod]
    [DataRow(1440)]
    [DataRow(320)]
    [DataRow(390)]
    public async Task VersionedAdminAnswerHasImmediateFeedbackAndSafeCorrectionWithoutWorkspaceReload(int width)
    {
        if (Environment.GetEnvironmentVariable("LENSARR_BROWSER_TESTS") != "1" && TestContext.Properties["BrowserTests"]?.ToString() != "true")
        {
            Assert.Inconclusive("Opt in with tests/browser.runsettings after building the frontend.");
        }
        await using var fixture = new PublicNoticeWebFixture();
        await fixture.StartAsync();
        var (batch, _) = await fixture.QueueAsync(3);
        var mail = fixture.Protection.ReadMail((await fixture.Data.Store.ReadAllAsync<ReportDelivery>()).Single(delivery => delivery.PersonId == "first").NoticeContentCiphertext);
        await fixture.Data.PublicKeeps.CreateBulkAsync(mail.Token!, mail.KeepProof!, [0, 1], "Please retain", default);
        var keeps = (await fixture.Data.Store.ReadAllAsync<KeepRequest>()).OrderBy(keep => keep.ItemKey, StringComparer.Ordinal).ToArray();
        var keep = keeps[0];
        var legacy = keeps[1] with { Status = "accepted" };
        var manual = new Protection { Id = "manual-independent", ItemKey = keep.ItemKey, Name = "Independent manual protection", CreatedBy = "administrator" };
        await fixture.Data.Store.WriteAsync(legacy);
        await fixture.Data.Store.WriteAsync(manual);
        var before = ModelJson.Change((await fixture.Data.Store.ReadAsync<CleanupBatch>(batch.Id))!).Json;
        var start = new ProcessStartInfo("node") { WorkingDirectory = fixture.Root, UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("tests/browser/keep-decisions.cjs");
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { origin = fixture.BaseUrl.TrimEnd('/'), width, keepId = keep.Id, legacyId = legacy.Id }));
        process.StandardInput.Close();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
        TestContext.WriteLine(await output);
        TestContext.WriteLine(await error);
        Assert.AreEqual(0, process.ExitCode);
        var current = (await fixture.Data.Store.ReadAsync<KeepRequest>(keep.Id))!;
        Assert.AreEqual("declined", current.Status);
        Assert.AreEqual(2, current.DecisionVersion);
        Assert.AreEqual("Correct this answer while preserving manual rules", current.DecisionReason);
        Assert.AreEqual(1, (await fixture.Data.Store.ReadAllAsync<Protection>()).Length);
        Assert.AreEqual(ModelJson.Change(manual).Json, ModelJson.Change((await fixture.Data.Store.ReadAsync<Protection>(manual.Id))!).Json);
        Assert.AreEqual(before, ModelJson.Change((await fixture.Data.Store.ReadAsync<CleanupBatch>(batch.Id))!).Json);
        Assert.AreEqual(0, fixture.Data.Sender.Calls);
    }
}
