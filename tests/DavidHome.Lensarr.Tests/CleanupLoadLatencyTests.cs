using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Claims;
using System.Text.Json;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Controllers;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.Lensarr.Tests;

[TestClass]
[DoNotParallelize]
public sealed class CleanupLoadLatencyTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task CounterHeavyGlobalPagesReportLatencyAndEnforceControlledBudget()
    {
        Assert.IsFalse(Debugger.IsAttached);
        var strict = Environment.GetEnvironmentVariable("LENSARR_CLEANUP_STRICT_LATENCY") == "1";
        TestContext.WriteLine($"Strict <1000ms: {strict}; runtime: {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}; processors: {Environment.ProcessorCount}; debugger: {Debugger.IsAttached}");
        var databasePath = await CleanupLoadFixture.DatabaseAsync();
        var timings = new ConcurrentBag<(string Name, double Milliseconds)>();
        var reportingSource = ReportingActivity.Source;
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source == reportingSource,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity =>
            {
                if (activity.OperationName.StartsWith("reporting.tv-discovery", StringComparison.Ordinal))
                {
                    timings.Add((activity.OperationName, activity.Duration.TotalMilliseconds));
                }
            }
        };
        ActivitySource.AddActivityListener(listener);
        var controller = new TvDiscoveryController(new SqliteTvDiscoveryQueries(databasePath))
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, "admin")], "synthetic"))
                }
            }
        };
        foreach (var root in new string?[] { null, "title-show-0" })
        {
            foreach (var view in new[] { "grouped", "seasons", "episodes" })
            {
                foreach (var size in new[] { 24, 96 })
                {
                    foreach (var shown in new[] { false, true, false })
                    {
                        timings.Clear();
                        controller.HttpContext.Request.QueryString = new QueryString("?pageSize=" + size);
                        var watch = Stopwatch.StartNew();
                        var result = (OkObjectResult)await controller.PreviewAsync(new CleanupPolicy { IncludeNeverPlayed = root is not null }, new ListingRequest { TitleKey = root, PageSize = size, ShowBlocked = shown }, view);
                        var queryMs = watch.Elapsed.TotalMilliseconds;
                        var payload = JsonSerializer.SerializeToUtf8Bytes(result.Value, ModelJson.Options);
                        var sample = JsonSerializer.Serialize(new
                        {
                            view,
                            root,
                            size,
                            shown,
                            totalMs = watch.Elapsed.TotalMilliseconds,
                            queryMs,
                            bytes = payload.Length,
                            stages = timings.OrderByDescending(item => item.Milliseconds).Select(item => new { item.Name, item.Milliseconds })
                        });
                        TestContext.WriteLine(sample);
                        if (strict)
                        {
                            Assert.IsTrue(watch.Elapsed.TotalMilliseconds < 1000, sample);
                        }
                        Assert.IsTrue(timings.Any(item => item.Name == "reporting.tv-discovery"), "Stage capture must observe the real discovery read.");
                    }
                }
            }
        }
    }
}
