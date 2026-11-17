using System.Diagnostics;
using System.Net;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;
using Microsoft.Extensions.DependencyInjection;

namespace DavidHome.Lensarr.Tests;

[TestClass]
[DoNotParallelize]
public sealed class NoticeArtworkBrowserTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task AdminPreviewDisplaysCachedArtworkAndFallbackWithoutProviderRequests()
    {
        if (Environment.GetEnvironmentVariable("LENSARR_BROWSER_TESTS") != "1" && TestContext.Properties["BrowserTests"]?.ToString() != "true")
        {
            Assert.Inconclusive("Opt in with tests/browser.runsettings after building frontend assets.");
        }

        using var images = new ArtworkFixture();
        var image = (await images.Cache.UpdateAsync(images.Key, images.Connection, new("poster"), default)).Image!;
        var providerRequests = images.Requests.Count;
        await using var data = new TestFixture();
        await data.InitializeAsync();
        await PublicNoticeTestPlan.CreateAsync(data, items: 2, secondRecipient: false);
        var source = (await data.Store.ReadAllAsync<SourceItem>()).Single(item => item.Title == "Feature 000");
        await data.Store.WriteAsync(source with { PosterImage = image });
        await using var app = new StartupApplicationFixture { RunBackgroundOperations = false };
        app.ConfigureServices = services =>
        {
            services.AddSingleton<IArtworkFiles>(images.Files);
            services.AddSingleton<IArtworkCache>(images.Cache);
        };
        await app.SeedAsync(async store =>
        {
            await store.WriteManyAsync(await data.Store.ReadAllAsync<Connection>());
            await store.WriteManyAsync(await data.Store.ReadAllAsync<SourceItem>());
            await store.WriteManyAsync(await data.Store.ReadAllAsync<ContentIdentity>());
            await store.WriteManyAsync(await data.Store.ReadAllAsync<Person>());
            await store.WriteManyAsync(await data.Store.ReadAllAsync<CleanupBatch>());
            await store.WriteManyAsync(await data.Store.ReadAllAsync<AppSettings>());
        });
        await MediaHistoryHttpTests.StartAsync(app);
        await MediaHistoryHttpTests.SignInAsync(app, "notice-art-browser", null, true);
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
        start.ArgumentList.Add(Path.Combine(repository, "tests/browser/notice-artwork.cjs"));
        start.Environment["LENSARR_TEST_URL"] = app.Client.BaseAddress!.ToString().TrimEnd('/');
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(90));
        TestContext.WriteLine(await output);
        TestContext.WriteLine(await error);
        Assert.AreEqual(0, process.ExitCode, await error);
        var route = "/api/v1/artwork/cached/" + image.Key;
        using var hit = await app.Client.GetAsync(route);
        Assert.AreEqual(HttpStatusCode.OK, hit.StatusCode);
        CollectionAssert.AreEqual(ArtworkFixture.Png, await hit.Content.ReadAsByteArrayAsync());
        TestContext.WriteLine("HTTP cache header: " + hit.Headers.CacheControl);
        Assert.IsTrue(hit.Headers.CacheControl!.Private || hit.Headers.CacheControl.NoStore && hit.Headers.CacheControl.NoCache);
        using var anonymous = new HttpClient { BaseAddress = app.Client.BaseAddress };
        using var denied = await anonymous.GetAsync(route);
        Assert.AreEqual(HttpStatusCode.Unauthorized, denied.StatusCode);
        File.Delete(Path.Combine(images.Path, image.Key + ".image"));
        using var missing = await app.Client.GetAsync(route);
        Assert.AreEqual(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.AreEqual(providerRequests, images.Requests.Count);
    }
}
