using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
[DoNotParallelize]
public sealed class CleanupExecutionOutcomeBrowserTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task HistoryShowsZeroPartialAndUncertainOutcomesOnDesktopAndMobile()
    {
        if (Environment.GetEnvironmentVariable("LENSARR_BROWSER_TESTS") != "1" && TestContext.Properties["BrowserTests"]?.ToString() != "true")
        {
            Assert.Inconclusive("Opt in to the isolated browser fixture after building frontend assets.");
        }
        Assert.IsFalse(Debugger.IsAttached);
        await using var fixture = new PublicNoticeWebFixture();
        await fixture.StartAsync();
        var zero = CleanupPlanRecordsFixture.Batch("zero", BatchStatus.Completed);
        zero.Name = "Cleanup without changes";
        zero.ExecutionConfirmedAt = fixture.Data.Now;
        zero.FinishedAt = fixture.Data.Now;
        foreach (var target in zero.Targets)
        {
            target.Status = TargetStatus.Skipped;
            target.AttemptedAt = null;
            target.Result = "The provider returned HTTP 400. Verify its URL, permissions and API credential.";
            target.Actions = [new() { Kind = "delete", Provider = ProviderKind.Plex, ConnectionName = "Plex", Status = "skipped", Result = "Execution stopped before this operation was started." }];
        }
        var partial = new CleanupBatch
        {
            Id = "partial",
            Name = "Monitoring only",
            Status = BatchStatus.Completed,
            CreatedAt = fixture.Data.Now,
            Targets = [new() { ItemKey = "partial-item", Status = TargetStatus.Skipped, Actions = [new() { Kind = "unmonitor", Status = "succeeded", AttemptedAt = fixture.Data.Now }] }]
        };
        var uncertain = new CleanupBatch
        {
            Id = "uncertain",
            Name = "Needs independent verification",
            Status = BatchStatus.Completed,
            CreatedAt = fixture.Data.Now,
            Targets = [new() { ItemKey = "uncertain-item", Status = TargetStatus.Uncertain, Actions = [new() { Kind = "delete", Status = "uncertain", AttemptedAt = fixture.Data.Now }] }]
        };
        await fixture.Data.Store.WriteManyAsync(new[] { zero, partial, uncertain });
        foreach (var temperature in new[] { "cold", "repeat" })
        {
            var watch = Stopwatch.StartNew();
            var headers = await fixture.Data.Listings.ReadAsync<CleanupPlanSummary>(new() { Activity = "history" });
            var serverReadMs = watch.Elapsed.TotalMilliseconds;
            var bytes = JsonSerializer.SerializeToUtf8Bytes(headers, ModelJson.Options);
            var serializeMs = watch.Elapsed.TotalMilliseconds - serverReadMs;
            TestContext.WriteLine(JsonSerializer.Serialize(new { temperature, serverReadMs, serializeMs, payloadBytes = bytes.Length }));
        }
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
        start.ArgumentList.Add("tests/browser/cleanup-execution-outcomes.cjs");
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
