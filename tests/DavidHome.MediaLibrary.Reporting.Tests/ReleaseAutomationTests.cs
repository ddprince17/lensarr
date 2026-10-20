using System.Diagnostics;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class ReleaseAutomationTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task DeploymentPreservesVolumesAndRejectsSupersededOrUnverifiedImages()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GitVersion.yml")))
        {
            root = root.Parent;
        }
        Assert.IsNotNull(root);
        var start = new ProcessStartInfo("python3")
        {
            WorkingDirectory = root.FullName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        start.ArgumentList.Add("scripts/test-deployment.py");
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            TestContext.WriteLine(await stdout);
            Assert.AreEqual(0, process.ExitCode, await stderr);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }

    [TestMethod]
    public async Task GitVersionHonorsBranchPolicyAndPublishedHistory()
    {
        if (TestContext.Properties["VersionTests"]?.ToString() != "true")
        {
            Assert.Inconclusive("Enable VersionTests through tests/ci.runsettings to run real GitVersion fixtures.");
        }
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GitVersion.yml")))
        {
            root = root.Parent;
        }
        Assert.IsNotNull(root);
        var start = new ProcessStartInfo("python3")
        {
            WorkingDirectory = root.FullName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        start.ArgumentList.Add("scripts/test-versioning.py");
        start.ArgumentList.Add("--restore");
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            TestContext.WriteLine(await stdout);
            Assert.AreEqual(0, process.ExitCode, await stderr);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }
}
