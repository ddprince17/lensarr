using System.Diagnostics;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
[DoNotParallelize]
public sealed class CleanupEligibilityBrowserTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task KnownIneligibleRowsAreHiddenOrDisabledBeforeSelection()
    {
        if (Environment.GetEnvironmentVariable("LENSARR_BROWSER_TESTS") != "1" && TestContext.Properties["BrowserTests"]?.ToString() != "true")
        {
            Assert.Inconclusive("Opt in with tests/browser.runsettings after building frontend assets.");
        }
        await using var app = new StartupApplicationFixture();
        await using (var data = new TestFixture())
        {
            var seed = await TvBrowseFixture.SeedAsync(data, 3, 31, unknown: false);
            await app.SeedAsync(async store =>
            {
                await store.WriteManyAsync(await data.Store.ReadAllAsync<Connection>());
                await store.WriteManyAsync((await data.Store.ReadAllAsync<SourceItem>()).Select(source => source with
                {
                    Title = source.ExternalId == "show-1" ? "Harbor" : source.Title,
                    SeriesTitle = source.SeriesExternalId == "show-1" ? "Harbor" : source.SeriesTitle
                }));
                await store.WriteManyAsync(await data.Store.ReadAllAsync<ContentIdentity>());
                await store.WriteAsync(new Protection { Id = "family", Name = "Family", ItemKey = seed.Roots[0] });
            });
        }
        await MediaHistoryHttpTests.StartAsync(app);
        await MediaHistoryHttpTests.SignInAsync(app, "history-browser", null, true);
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
        start.ArgumentList.Add(Path.Combine(repository, "tests/browser/cleanup-eligibility.cjs"));
        start.Environment["LENSARR_TEST_URL"] = app.Client.BaseAddress!.ToString().TrimEnd('/');
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(120));
        TestContext.WriteLine(await output);
        TestContext.WriteLine(await error);
        Assert.AreEqual(0, process.ExitCode, await error);
    }
}
