using System.Diagnostics;

namespace DavidHome.Lensarr.Tests;

[TestClass]
[DoNotParallelize]
public sealed class StartupBrowserTests
{
    public TestContext TestContext { get; set; } = null!;

    [DataTestMethod]
    [DataRow("ready")]
    [DataRow("failed")]
    public async Task PreparationFeedbackPreservesSignInAndNeverLoadsDependentFeaturesEarly(string outcome)
    {
        if (Environment.GetEnvironmentVariable("LENSARR_BROWSER_TESTS") != "1" && TestContext.Properties["BrowserTests"]?.ToString() != "true")
        {
            Assert.Inconclusive("Opt in with tests/browser.runsettings after building frontend assets.");
        }
        await using var fixture = new StartupApplicationFixture();
        fixture.Control.FailurePhase = outcome == "failed" ? "reporting" : null;
        await fixture.StartAsync();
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
        start.ArgumentList.Add("tests/browser/startup.cjs");
        start.Environment["LENSARR_TEST_URL"] = fixture.Client.BaseAddress!.ToString().TrimEnd('/');
        start.Environment["LENSARR_STARTUP_OUTCOME"] = outcome;
        start.Environment["LENSARR_STARTUP_ARTIFACT_PATH"] = Path.Combine(Path.GetTempPath(), "lensarr-startup-browser", outcome);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(90));
        TestContext.WriteLine(await output);
        TestContext.WriteLine(await error);
        Assert.AreEqual(0, process.ExitCode, await error);
    }
}
