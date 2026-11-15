using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using DavidHome.Lensarr.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
[DoNotParallelize]
public sealed class CleanupLoadBrowserTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task CounterHeavyNavigationAndToggleLatency()
    {
        Assert.IsFalse(Debugger.IsAttached);
        var concurrentImport = Environment.GetEnvironmentVariable("LENSARR_CLEANUP_CONCURRENT_IMPORT") == "1";
        CleanupLoadImportWorkload? import = null;
        var sourcePath = await CleanupLoadFixture.DatabaseAsync();
        var stages = new ConcurrentDictionary<string, ConcurrentBag<(string Name, double Milliseconds)>>();
        var reportingSource = ReportingActivity.Source;
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source == reportingSource,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity =>
            {
                if (activity.OperationName.StartsWith("reporting.tv-discovery", StringComparison.Ordinal) &&
                    stages.TryGetValue(activity.TraceId.ToString(), out var request))
                {
                    request.Add((activity.OperationName.Replace("reporting.tv-discovery", "discovery", StringComparison.Ordinal), activity.Duration.TotalMilliseconds));
                }
            }
        };
        ActivitySource.AddActivityListener(listener);
        await using var app = new StartupApplicationFixture
        {
            EnvironmentName = "Production",
            RunBackgroundOperations = false,
            ConfigureApplication = application =>
            {
                application.MapPost("/_cleanup-load-test/import", async () => new { id = await import!.StartAsync() });
                application.Use(async (context, next) =>
            {
                var importPhase = import?.Phase ?? "idle";
                var requestStart = DateTimeOffset.UtcNow;
                using var request = new Activity("cleanup-load-test").SetIdFormat(ActivityIdFormat.W3C).Start();
                var timings = new ConcurrentBag<(string Name, double Milliseconds)>();
                stages[request.TraceId.ToString()] = timings;
                context.Response.OnStarting(() =>
                {
                    context.Response.Headers["X-Test-Import-Phase"] = importPhase;
                    context.Response.Headers["X-Test-Request-Start"] = requestStart.ToString("O", CultureInfo.InvariantCulture);
                    context.Response.Headers["Server-Timing"] = string.Join(",", timings.Select(item =>
                        item.Name + ";dur=" + item.Milliseconds.ToString("F2", CultureInfo.InvariantCulture)));
                    return Task.CompletedTask;
                });
                await next(context);
                stages.TryRemove(request.TraceId.ToString(), out _);
            });
            }
        };
        Directory.CreateDirectory(Path.GetDirectoryName(app.DatabasePath)!);
        await using (var source = new SqliteConnection("Data Source=" + sourcePath + ";Mode=ReadOnly;Pooling=False"))
        {
            await using (var destination = new SqliteConnection("Data Source=" + app.DatabasePath))
            {
                await source.OpenAsync();
                await destination.OpenAsync();
                source.BackupDatabase(destination);
            }
        }
        await MediaHistoryHttpTests.StartAsync(app);
        await MediaHistoryHttpTests.SignInAsync(app, "load-browser", null, true);
        await using var replay = concurrentImport ? await CleanupLoadImportWorkload.CreateAsync(app.DatabasePath, TestContext) : null;
        import = replay;
        var repository = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(repository, "DavidHome.Lensarr.sln")))
        {
            repository = Directory.GetParent(repository)!.FullName;
        }
        var start = new ProcessStartInfo("node")
        {
            WorkingDirectory = repository,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add(Path.Combine(repository, "tests/browser/cleanup-load-latency.cjs"));
        start.Environment["LENSARR_TEST_URL"] = app.Client.BaseAddress!.ToString().TrimEnd('/');
        var output = Environment.GetEnvironmentVariable("LENSARR_LOAD_OUTPUT") ?? Path.Combine(repository, "artifacts", "browser", "cleanup-load-latency.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        start.Environment["LENSARR_LOAD_OUTPUT"] = output;
        start.Environment["LENSARR_LOAD_CONDITIONS"] = System.Text.Json.JsonSerializer.Serialize(new
        {
            runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            os = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
            processors = Environment.ProcessorCount,
            debuggerAttached = Debugger.IsAttached,
            configuration = GetType().Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()!.Configuration,
            environment = "Production",
            synthetic = true,
            concurrentImport,
            scheduledWorker = false,
            movies = 720,
            series = 152,
            episodes = 3590,
            counters = 40482,
            people = 9,
            events = 0
        });
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(5));
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
        }
        TestContext.WriteLine(await stdout);
        TestContext.WriteLine(await stderr);
        Assert.AreEqual(0, process.ExitCode, await stderr);
    }
}
