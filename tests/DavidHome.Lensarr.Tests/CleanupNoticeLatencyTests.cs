using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
[DoNotParallelize]
public sealed class CleanupNoticeLatencyTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task RepresentativePreparationReportsColdAndRepeatStages()
    {
        Assert.IsFalse(Debugger.IsAttached);
        await using var fixture = new TestFixture();
        var historyCount = int.TryParse(Environment.GetEnvironmentVariable("LENSARR_DRAFT_HISTORY_COUNT"), out var count) ? count : 2000;
        var (keys, fingerprints) = await CleanupDraftFixture.SeedAsync(fixture, historyCount);
        var settings = await fixture.Store.ReadAsync<AppSettings>("settings") ?? new();
        settings.Smtp.Host = "smtp.invalid";
        settings.RequireNotices = true;
        await fixture.Store.WriteAsync(settings);
        fixture.Plex.ReadFailure = new InvalidOperationException("Preparation must use imported evidence.");
        fixture.Plex.VerificationFailure = fixture.Plex.ReadFailure;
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
            var batch = await fixture.Cleanup.CreateAsync("Isolated timing", new CleanupPolicy { IncludeNeverPlayed = true, MinimumAgeDays = 90 }, keys, "isolated", default, fingerprints);
            stages.Clear();
            var watch = Stopwatch.StartNew();
            using (var import = await fixture.Gate.EnterImportAsync(default))
            {
                var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var blocked = import.ReadExternalAsync(() => release.Task, default);
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    batch = await fixture.Workflow.StartNoticesAsync(batch.Id, "isolated", timeout.Token, 7, "admin@example.invalid", true, true);
                }
                finally
                {
                    release.SetResult(true);
                    await blocked;
                }
            }
            Assert.AreEqual(BatchStatus.Notices, batch.Status);
            Assert.IsNull(batch.DeleteAfter);
            Assert.AreEqual(7, batch.NoticeDays);
            Assert.IsTrue(batch.NotifyByEmail);
            var serverMs = watch.Elapsed.TotalMilliseconds;
            var payload = JsonSerializer.SerializeToUtf8Bytes(batch, ModelJson.Options);
            TestContext.WriteLine(JsonSerializer.Serialize(new { temperature, titles = keys.Length, episodes = 898, history = historyCount, serverMs, serializationMs = watch.Elapsed.TotalMilliseconds - serverMs, bytes = payload.Length, debugger = Debugger.IsAttached, stages = stages.OrderByDescending(stage => stage.Ms).Select(stage => new { stage.Name, stage.Ms, stage.Commands }) }));
            Assert.AreEqual(441, batch.Targets.Count);
            Assert.AreEqual(898, batch.Targets.Sum(target => target.EpisodeSourceItemIds.Length));
            if (Environment.GetEnvironmentVariable("LENSARR_CLEANUP_STRICT_LATENCY") == "1")
            {
                Assert.IsTrue(serverMs < 1000, "Notice preparation must complete below 1000ms.");
            }
            batch.Status = BatchStatus.Cancelled;
            await fixture.Store.WriteAsync(batch);
        }
    }
}
