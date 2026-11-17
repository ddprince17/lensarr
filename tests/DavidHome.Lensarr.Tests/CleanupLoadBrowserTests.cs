using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Net.Http.Json;
using System.Text.Json;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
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
                application.MapPost("/_cleanup-load-test/import", async (string? phase) => new { id = await import!.StartAsync(phase == "projection") });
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
        await using var replay = concurrentImport ? await CleanupLoadImportWorkload.CreateAsync(app.DatabasePath, app.Services.GetRequiredService<SyncStatus>(), TestContext) : null;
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
        if (replay is not null)
        {
            replay.OutputPath = output;
        }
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
            syntheticHealthRenewedAt = CleanupLoadFixture.SyntheticHealthRenewedAt,
            concurrentImport,
            scheduledWorker = false,
            reducedMotion = true,
            movies = 720,
            series = 152,
            episodes = 3590,
            counters = 40482,
            people = 9,
            events = 0
        });
        TestContext.WriteLine("Cleanup browser conditions: " + start.Environment["LENSARR_LOAD_CONDITIONS"]);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        var errorOutput = "";
        try
        {
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(5));
        }
        finally
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                var outputText = await stdout.WaitAsync(TimeSpan.FromSeconds(5));
                errorOutput = await stderr.WaitAsync(TimeSpan.FromSeconds(5));
                foreach (var line in (outputText + Environment.NewLine + errorOutput).Split(Environment.NewLine))
                {
                    TestContext.WriteLine(SyncDiagnosticFormatter.Sanitize(line, ["synthetic-history-password"], null));
                }
            }
            catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or TimeoutException or IOException)
            {
                var diagnostics = app.Services.GetRequiredService<IExceptionDiagnostics>();
                var sanitized = diagnostics.Sanitize(exception, new Connection { Id = "synthetic-cleanup-load", BaseUrl = "http://synthetic.invalid" });
                app.Services.GetRequiredService<ILogger<CleanupLoadBrowserTests>>().LogWarning(sanitized,
                    "Could not finish cleanup browser diagnostics for process {ProcessId}.", process.Id);
                TestContext.WriteLine(sanitized.ToString());
            }
        }
        Assert.AreEqual(0, process.ExitCode, SyncDiagnosticFormatter.Sanitize(errorOutput, ["synthetic-history-password"], null));
        if (replay is not null)
        {
            await MeasureScopedImportReadsAsync(app, replay, output);
        }
    }
    private async Task MeasureScopedImportReadsAsync(StartupApplicationFixture app, CleanupLoadImportWorkload replay, string output)
    {
        var session = await app.Client.GetFromJsonAsync<JsonElement>("/api/v1/auth/session");
        await replay.StartAsync();
        var strict = Environment.GetEnvironmentVariable("LENSARR_CLEANUP_STRICT_LATENCY") == "1";
        foreach (var view in new[] { "grouped", "seasons", "episodes" })
        {
            foreach (var size in new[] { 24, 96 })
            {
                foreach (var shown in new[] { false, true, false })
                {
                    using var request = new HttpRequestMessage(HttpMethod.Post,
                        $"/api/v1/tv/discover/preview?view={view}&titleKey=title-show-0&pageSize={size}&showBlocked={shown.ToString().ToLowerInvariant()}")
                    {
                        Content = JsonContent.Create(new CleanupPolicy { IncludeNeverPlayed = true })
                    };
                    request.Headers.Add("X-CSRF-TOKEN", session.GetProperty("csrf").GetString());
                    var watch = Stopwatch.StartNew();
                    using var response = await app.Client.SendAsync(request);
                    var bytes = await response.Content.ReadAsByteArrayAsync();
                    var elapsed = watch.Elapsed.TotalMilliseconds;
                    Assert.IsTrue(response.IsSuccessStatusCode);
                    using var body = JsonDocument.Parse(bytes);
                    var phase = response.Headers.GetValues("X-Test-Import-Phase").Single();
                    Assert.IsTrue(phase is "canonical-write" or "projection" or "commit");
                    Assert.IsTrue(body.RootElement.GetProperty("items").GetArrayLength() > 0);
                    var evidence = JsonSerializer.Serialize(new
                    {
                        kind = "concurrent-scoped-http",
                        view,
                        size,
                        shown,
                        strict,
                        ms = elapsed,
                        rows = body.RootElement.GetProperty("items").GetArrayLength(),
                        bytes = bytes.Length,
                        importPhaseAtRequestStart = phase,
                        requestStartUtc = response.Headers.GetValues("X-Test-Request-Start").Single(),
                        serverTiming = response.Headers.GetValues("Server-Timing").Single()
                    });
                    TestContext.WriteLine(evidence);
                    await File.AppendAllTextAsync(output, evidence + Environment.NewLine);
                    if (strict)
                    {
                        Assert.IsTrue(elapsed < 1000, evidence);
                    }
                }
            }
        }
    }

}
