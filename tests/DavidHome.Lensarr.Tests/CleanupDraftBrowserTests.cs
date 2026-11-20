using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using DavidHome.Lensarr.Contracts;

namespace DavidHome.Lensarr.Tests;

[TestClass]
[DoNotParallelize]
public sealed class CleanupDraftBrowserTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task RepresentativeDraftClickReportsActualApiAndUsableRendering()
    {
        if (Environment.GetEnvironmentVariable("LENSARR_BROWSER_TESTS") != "1" && TestContext.Properties["BrowserTests"]?.ToString() != "true")
        {
            Assert.Inconclusive("Opt in to the isolated browser fixture after building frontend assets.");
        }
        Assert.IsFalse(Debugger.IsAttached);
        await using var fixture = new PublicNoticeWebFixture();
        await fixture.StartAsync();
        await CleanupDraftFixture.SeedAsync(fixture.Data);
        var settings = await fixture.Data.Store.ReadAsync<Models.AppSettings>("settings") ?? new();
        settings.Smtp.Host = "smtp.invalid";
        settings.RequireNotices = true;
        await fixture.Data.Store.WriteAsync(settings);
        var stages = new ConcurrentBag<object>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source == ReportingActivity.Source,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity =>
            {
                if (activity.OperationName.StartsWith("cleanup.", StringComparison.Ordinal))
                {
                    stages.Add(new { stage = activity.OperationName, ms = activity.Duration.TotalMilliseconds, commands = activity.Events.Count(item => item.Name == "storage.sql.command") });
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
        start.ArgumentList.Add("tests/browser/cleanup-draft-latency.cjs");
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
