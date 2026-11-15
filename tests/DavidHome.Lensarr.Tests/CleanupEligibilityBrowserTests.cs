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
            var shared = seed.Episodes.Where(source => source.SeriesExternalId == "show-2").Take(2).ToArray();
            await app.SeedAsync(async store =>
            {
                await store.WriteManyAsync(await data.Store.ReadAllAsync<Connection>());
                await store.WriteManyAsync((await data.Store.ReadAllAsync<SourceItem>()).Select(source => source with
                {
                    Title = source.ExternalId == "show-1" ? "Harbor" : source.ExternalId == "show-2" ? "Shared Bay" : source.Title,
                    SeriesTitle = source.SeriesExternalId == "show-1" ? "Harbor" : source.SeriesExternalId == "show-2" ? "Shared Bay" : source.SeriesTitle,
                    Poster = new ArtworkReference(source.Kind == MediaKind.Series ? "/library/metadata/" + source.ExternalId + "/thumb/1234567" : "/library/metadata/episode-" + source.ExternalId + "/thumb/1234567"),
                    SeasonExternalId = source.Kind == MediaKind.Episode ? "season-" + source.SeasonNumber : null,
                    SeasonPoster = source.Kind == MediaKind.Episode ? new ArtworkReference(source.SeasonNumber == 0 ?
                        "/library/metadata/" + source.SeriesExternalId + "/thumb/7654321" : "/library/metadata/season-" + source.SeasonNumber + "/thumb/1234567") : null,
                    Files = source.Id == shared[1].Id ? shared[0].Files : source.Files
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
