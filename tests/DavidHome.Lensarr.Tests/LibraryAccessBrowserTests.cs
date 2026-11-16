using System.Diagnostics;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
[DoNotParallelize]
public sealed class LibraryAccessBrowserTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task LibraryAccessUsesRealApiAcrossDesktopAndMobile()
    {
        if (Environment.GetEnvironmentVariable("LENSARR_BROWSER_TESTS") != "1" && TestContext.Properties["BrowserTests"]?.ToString() != "true")
        {
            Assert.Inconclusive("Opt in with tests/browser.runsettings after building frontend assets.");
        }
        await using var app = new StartupApplicationFixture { RunBackgroundOperations = false };
        await app.SeedAsync(async store =>
        {
            await LibraryAccessHttpTests.SeedAsync(store);
            var owner = (await store.ReadAsync<ExternalUser>("plex-account"))!;
            await store.WriteAsync(owner with { ExternalId = "1", ProviderAccountId = "42" });
            var ownerAccess = (await store.ReadAsync<AccountLibraryAccess>("plex-account"))!;
            await store.WriteAsync(ownerAccess with { ExternalId = "1" });
            foreach (var kind in new[] { ProviderKind.Seerr, ProviderKind.Tautulli })
            {
                var id = kind.ToString();
                await store.WriteAsync(new Connection { Id = id, Name = id, Kind = kind, Enabled = true });
                await store.WriteAsync(new ExternalUser { Id = id + "-account", ConnectionId = id, ExternalId = "7", PersonId = "person", Name = "Viewer" });
            }

            var now = DateTimeOffset.UtcNow;
            await store.WriteAsync(new Connection { Id = "blocked", Name = "Restricted Plex", Kind = ProviderKind.Plex, ServerIdentity = "blocked", Enabled = true });
            await store.WriteAsync(new LibraryCatalog { Id = "blocked", ServerIdentity = "blocked", Libraries = [new("movies", "Restricted Movies", "movie")] });
            await store.WriteAsync(new Person { Id = "mixed", Name = "Unknown Viewer", LibraryAccess = new(), LibraryGrants = [new("jf:movies", now.AddHours(24))] });
            await store.WriteManyAsync(new[] { "plex", "jf", "blocked" }.Select(id => new ExternalUser { Id = "mixed-" + id, ConnectionId = id, ExternalId = "8", PersonId = "mixed", Name = "Viewer" }));
            await store.WriteManyAsync(new[]
            {
                new AccountLibraryAccess { Id = "mixed-plex", ConnectionId = "plex", ExternalId = "8", ServerIdentity = "plex", Status = LibraryAccessStatus.Unknown, Reason = LibraryAccessReason.Unavailable, ObservedAt = now },
                new AccountLibraryAccess { Id = "mixed-jf", ConnectionId = "jf", ExternalId = "8", ServerIdentity = "jf", Status = LibraryAccessStatus.Verified, Reason = LibraryAccessReason.None, LibraryIds = ["movies"], VerifiedAt = now, ObservedAt = now },
                new AccountLibraryAccess { Id = "mixed-blocked", ConnectionId = "blocked", ExternalId = "8", ServerIdentity = "blocked", Status = LibraryAccessStatus.Denied, Reason = LibraryAccessReason.AccountDisabled, ObservedAt = now }
            });
        });
        await MediaHistoryHttpTests.StartAsync(app);
        await MediaHistoryHttpTests.SignInAsync(app, "access-browser", null, true);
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
        start.ArgumentList.Add("tests/browser/library-access.cjs");
        start.Environment["LENSARR_TEST_URL"] = app.Client.BaseAddress!.ToString().TrimEnd('/');
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(90));
        TestContext.WriteLine(await output);
        TestContext.WriteLine(await error);
        Assert.AreEqual(0, process.ExitCode, await error);
        Assert.AreEqual(0, app.Sender.Calls);
    }
}
