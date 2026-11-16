using System.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
[DoNotParallelize]
public sealed class PeopleBulkBrowserTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public Task BulkSelectionAndPreferencesWorkAcrossPagesAndMobile() => RunAsync(120);

    [TestMethod]
    public Task LargeDirectoryMeetsRenderedPeopleBudget() => RunAsync(5000);

    private async Task RunAsync(int peopleCount)
    {
        if (Environment.GetEnvironmentVariable("LENSARR_BROWSER_TESTS") != "1" && TestContext.Properties["BrowserTests"]?.ToString() != "true")
        {
            Assert.Inconclusive("Opt in with tests/browser.runsettings after building frontend assets.");
        }
        await using var app = new StartupApplicationFixture { RunBackgroundOperations = false };
        var timings = new PeopleTimingFilter();
        app.ConfigureApplication = application => application.Services.GetRequiredService<IOptions<MvcOptions>>().Value.Filters.Add(timings);
        var seed = AnalyticsScalabilityFixture.Create(peopleCount, 3);
        var recent = DateTimeOffset.UtcNow.AddDays(-2);
        seed = seed with
        {
            Connections = seed.Connections.Select(connection => connection with { LastSuccessfulSync = recent }).ToArray(),
            Events = seed.Events.Select(play => play with { StartedAt = recent, EndedAt = recent.AddMinutes(5) }).ToArray(),
            Counters = seed.Counters.Select(counter => counter with { LastPlayedAt = counter.PlayCount > 0 ? recent : null }).ToArray()
        };
        var sample = seed.Events[0];
        var history = Enumerable.Range(0, 30000).Select(index => sample with
        {
            Id = "history-" + index,
            ExternalEventId = "history-" + index,
            StartedAt = DateTimeOffset.UtcNow.AddMinutes(-index),
            EndedAt = null
        });
        await app.SeedAsync(store => store.CommitAsync(seed.Connections.Select(ModelJson.Change).Concat(seed.Sources.Select(ModelJson.Change))
            .Concat(seed.Identities.Select(ModelJson.Change)).Concat(seed.People.Select(ModelJson.Change))
            .Concat(seed.Users.Select(ModelJson.Change)).Concat(seed.Events.Concat(history).Select(ModelJson.Change)).Concat(seed.Counters.Select(ModelJson.Change))));
        await MediaHistoryHttpTests.StartAsync(app);
        await MediaHistoryHttpTests.SignInAsync(app, "bulk-browser", null, true);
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
        start.ArgumentList.Add("tests/browser/people-bulk.cjs");
        start.Environment["LENSARR_PEOPLE_COUNT"] = peopleCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
        start.Environment["LENSARR_TEST_URL"] = app.Client.BaseAddress!.ToString().TrimEnd('/');
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(180));
        TestContext.WriteLine(await output);
        TestContext.WriteLine(await error);
        foreach (var timing in timings.Samples)
        {
            TestContext.WriteLine($"People server timing: {timing.Path}; controller/query {timing.ActionMs:F1} ms; MVC result/serialization {timing.SerializationMs:F1} ms.");
        }
        Assert.AreEqual(0, process.ExitCode, await error);
        Assert.AreEqual(0, app.Sender.Calls);
    }
}
