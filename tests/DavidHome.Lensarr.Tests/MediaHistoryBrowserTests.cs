using System.Diagnostics;

namespace DavidHome.Lensarr.Tests;

[TestClass]
[DoNotParallelize]
public sealed class MediaHistoryBrowserTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task CompactHistoryUsesRealApiAcrossDesktopMobileFiltersAndNavigation()
    {
        if (Environment.GetEnvironmentVariable("LENSARR_BROWSER_TESTS") != "1" && TestContext.Properties["BrowserTests"]?.ToString() != "true")
        {
            Assert.Inconclusive("Opt in with tests/browser.runsettings after building frontend assets.");
        }
        await using var app = new StartupApplicationFixture();
        await MediaHistoryHttpTests.SeedAsync(app);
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
        start.ArgumentList.Add(Path.Combine(repository, "tests/browser/media-history.cjs"));
        start.Environment["LENSARR_TEST_URL"] = app.Client.BaseAddress!.ToString().TrimEnd('/');
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(90));
        TestContext.WriteLine(await output);
        TestContext.WriteLine(await error);
        Assert.AreEqual(0, process.ExitCode, await error);
    }
}
