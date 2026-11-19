using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
[DoNotParallelize]
public sealed class CleanupPlanRecordBrowserTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task FrozenPlanRecordsSearchPageAndSwitchAcrossDesktopAndMobile()
    {
        if (Environment.GetEnvironmentVariable("LENSARR_BROWSER_TESTS") != "1" && TestContext.Properties["BrowserTests"]?.ToString() != "true")
        {
            Assert.Inconclusive("Opt in to the isolated browser fixture after building frontend assets.");
        }
        Assert.IsFalse(Debugger.IsAttached);
        await using var fixture = new PublicNoticeWebFixture();
        await fixture.StartAsync();
        await fixture.Data.Store.WriteManyAsync(new[]
        {
            CleanupPlanRecordsFixture.Batch(),
            CleanupPlanRecordsFixture.Batch("other"),
            CleanupPlanRecordsFixture.Batch("history", BatchStatus.Completed)
        });
        var stages = new ConcurrentBag<object>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source == ReportingActivity.Source,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity =>
            {
                if (activity.OperationName.StartsWith("cleanup.plan-", StringComparison.Ordinal))
                {
                    stages.Add(new { stage = activity.OperationName, ms = activity.Duration.TotalMilliseconds });
                }
            }
        };
        ActivitySource.AddActivityListener(listener);
        var start = new ProcessStartInfo("node")
        {
            WorkingDirectory = fixture.Root,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add("tests/browser/cleanup-plan-records.cjs");
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { origin = fixture.BaseUrl.TrimEnd('/') }));
        process.StandardInput.Close();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(90));
        TestContext.WriteLine(await output);
        TestContext.WriteLine(JsonSerializer.Serialize(new { serverStages = stages }));
        Assert.AreEqual(0, process.ExitCode, await error);
        Assert.AreEqual(0, fixture.Data.Plex.Deletes);
        Assert.AreEqual(0, fixture.Data.Sender.Calls);
    }
}
