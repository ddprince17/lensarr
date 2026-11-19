using System.Diagnostics;
using System.Text.Json;

namespace DavidHome.Lensarr.Tests;

[TestClass]
[DoNotParallelize]
public sealed class CleanupPlanOwnershipBrowserTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task OwnedCandidateShowsCurrentPlansAndCannotBeSelectedAcrossDesktopAndMobile()
    {
        if (Environment.GetEnvironmentVariable("LENSARR_BROWSER_TESTS") != "1" && TestContext.Properties["BrowserTests"]?.ToString() != "true")
        {
            Assert.Inconclusive("Opt in with tests/browser.runsettings after building frontend assets.");
        }

        await using var fixture = new PublicNoticeWebFixture();
        await fixture.StartAsync();
        var scopes = await CleanupPlanOwnershipTests.ScopesAsync(fixture.Data);
        await fixture.Data.Store.WriteAsync(CleanupPlanOwnershipTests.Batch("Current plan one", [scopes[0]]));
        await fixture.Data.Store.WriteAsync(CleanupPlanOwnershipTests.Batch("Current plan two", [scopes[0]]));

        var start = new ProcessStartInfo("node")
        {
            WorkingDirectory = fixture.Root,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add("tests/browser/cleanup-plan-ownership.cjs");
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new
        {
            origin = fixture.BaseUrl.TrimEnd('/'),
            itemKey = scopes[0].Key,
            itemTitle = scopes[0].Title
        }));
        process.StandardInput.Close();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
        TestContext.WriteLine(await output);
        TestContext.WriteLine(await error);
        Assert.AreEqual(0, process.ExitCode, await error);
        Assert.AreEqual(0, fixture.Data.Plex.Deletes);
        Assert.AreEqual(0, fixture.Data.Sender.Calls);
    }
}
