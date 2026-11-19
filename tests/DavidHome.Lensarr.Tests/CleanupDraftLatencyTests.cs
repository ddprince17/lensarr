using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
[DoNotParallelize]
public sealed class CleanupDraftLatencyTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task RepresentativeDraftReportsColdAndRepeatStagesWithoutProviderWork()
    {
        Assert.IsFalse(Debugger.IsAttached);
        await using var fixture = new TestFixture();
        var historyCount = int.TryParse(Environment.GetEnvironmentVariable("LENSARR_DRAFT_HISTORY_COUNT"), out var count) ? count : 2000;
        var (keys, fingerprints) = await CleanupDraftFixture.SeedAsync(fixture, historyCount);
        var stages = new ConcurrentBag<(string Name, double Ms, int Commands)>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source == ReportingActivity.Source,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity => stages.Add((activity.OperationName, activity.Duration.TotalMilliseconds, activity.Events.Count(item => item.Name == "storage.sql.command")))
        };
        ActivitySource.AddActivityListener(listener);
        foreach (var temperature in new[] { "cold", "repeat" })
        {
            stages.Clear();
            var watch = Stopwatch.StartNew();
            var batch = await fixture.Cleanup.CreateAsync("Isolated timing", new CleanupPolicy { IncludeNeverPlayed = true, MinimumAgeDays = 90 }, keys, "isolated", default, fingerprints);
            var serverMs = watch.Elapsed.TotalMilliseconds;
            var payload = JsonSerializer.SerializeToUtf8Bytes(batch, ModelJson.Options);
            TestContext.WriteLine(JsonSerializer.Serialize(new { temperature, titles = keys.Length, episodes = 898, history = historyCount, serverMs, serializationMs = watch.Elapsed.TotalMilliseconds - serverMs, bytes = payload.Length, debugger = Debugger.IsAttached, stages = stages.OrderByDescending(stage => stage.Ms).Select(stage => new { stage.Name, stage.Ms, stage.Commands }) }));
            Assert.AreEqual(441, batch.Targets.Count);
            Assert.AreEqual(898, batch.Targets.Sum(target => target.EpisodeSourceItemIds.Length));
            if (Environment.GetEnvironmentVariable("LENSARR_CLEANUP_STRICT_LATENCY") == "1")
            {
                Assert.IsTrue(serverMs < 1000, "Exact draft creation must complete below 1000ms.");
            }
            batch.Status = BatchStatus.Cancelled;
            await fixture.Store.WriteAsync(batch);
        }
    }
}
