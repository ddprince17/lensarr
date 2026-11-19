using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class CleanupReviewHttpTests
{
    public TestContext TestContext { get; set; } = null!;
    [TestMethod]
    public async Task StaleReviewReopenReturnsStoredSnapshotWithoutEnqueueAndExplicitRefreshIsDeduplicated()
    {
        await using var app = new PublicNoticeWebFixture();
        await app.StartAsync();
        var (store, job, evidence, review) = await CleanupReviewResultsTests.PrepareAsync(app.Data);
        Assert.IsTrue(await store.CompleteAsync(job, evidence, review, app.Data.Now, default));
        await app.Data.Store.WriteAsync(new Protection { Id = "changed-proof", ItemKey = review.Items.Single().ItemKey });
        var route = $"api/v1/cleanup/batches/{job.BatchId}/review";
        using var reopened = await app.PostAsync(route, new { expectedRevision = job.Revision, lastSeenGeneration = job.Generation, refresh = false });
        Assert.AreEqual(HttpStatusCode.Accepted, reopened.StatusCode);
        var stale = (await reopened.Content.ReadFromJsonAsync<CleanupReviewStatus>())!;
        Assert.AreEqual(job.Generation, stale.RequestedGeneration);
        Assert.AreEqual(review.Id, stale.ReviewId);
        Assert.IsTrue(stale.Stale);
        Assert.IsFalse(stale.CanConfirm);
        Assert.IsNull(await store.TryClaimAsync("unexpected-reopen", app.Data.Now, app.Data.Now.AddMinutes(1), default));
        using var refreshed = await app.PostAsync(route, new { expectedRevision = job.Revision, lastSeenGeneration = job.Generation, refresh = true });
        Assert.AreEqual(HttpStatusCode.Accepted, refreshed.StatusCode);
        var queued = (await refreshed.Content.ReadFromJsonAsync<CleanupReviewStatus>())!;
        Assert.AreEqual(job.Generation + 1, queued.RequestedGeneration);
        using var repeated = await app.PostAsync(route, new { expectedRevision = job.Revision, lastSeenGeneration = job.Generation, refresh = true });
        Assert.AreEqual(queued.RequestedGeneration, (await repeated.Content.ReadFromJsonAsync<CleanupReviewStatus>())!.RequestedGeneration);
        Assert.AreEqual(0, app.Data.Plex.Deletes);
        Assert.AreEqual(0, app.Data.Sender.Calls);
    }

    [TestMethod]
    public async Task PrepareReturnsPollingLocationAndStrictInputWithoutLoadingProviders()
    {
        await using var app = new PublicNoticeWebFixture();
        await app.StartAsync();
        var now = app.Data.Now;
        await app.Data.Store.WriteAsync(new CleanupBatch
        {
            Id = "review-http",
            Revision = 1,
            Status = BatchStatus.Ready,
            NoticesCompletedAt = now.AddDays(-1),
            DeleteAfter = now.AddDays(-1)
        });
        const string route = "api/v1/cleanup/batches/review-http/review";
        using var anonymous = app.PublicClient();
        using var denied = await anonymous.GetAsync(route + "/status");
        Assert.AreEqual(HttpStatusCode.Unauthorized, denied.StatusCode);
        using var csrf = await app.Admin.PostAsJsonAsync(route, new { expectedRevision = 1, refresh = false });
        Assert.AreEqual(HttpStatusCode.BadRequest, csrf.StatusCode);
        using var unknown = await app.PostAsync(route, new { expectedRevision = 1, refresh = false, execute = true });
        Assert.AreEqual(HttpStatusCode.BadRequest, unknown.StatusCode);
        using var missing = await app.PostAsync(route, new { expectedRevision = 1 });
        Assert.AreEqual(HttpStatusCode.BadRequest, missing.StatusCode);
        using var stale = await app.PostAsync(route, new { expectedRevision = 2, refresh = false });
        Assert.AreEqual(HttpStatusCode.Conflict, stale.StatusCode, await stale.Content.ReadAsStringAsync());
        using var prepared = await app.PostAsync(route, new { expectedRevision = 1, refresh = false });
        Assert.AreEqual(HttpStatusCode.Accepted, prepared.StatusCode);
        Assert.IsNotNull(prepared.Headers.Location);
        var first = (await prepared.Content.ReadFromJsonAsync<CleanupReviewStatus>())!;
        using var polled = await app.Admin.GetAsync(prepared.Headers.Location);
        Assert.AreEqual(HttpStatusCode.OK, polled.StatusCode);
        var second = (await polled.Content.ReadFromJsonAsync<CleanupReviewStatus>())!;
        Assert.AreEqual(first.RequestedGeneration, second.RequestedGeneration);
        Assert.IsFalse(second.CanConfirm);
        using var duplicate = await app.PostAsync(route, new { expectedRevision = 1, lastSeenGeneration = first.RequestedGeneration, refresh = true });
        Assert.AreEqual(first.RequestedGeneration, (await duplicate.Content.ReadFromJsonAsync<CleanupReviewStatus>())!.RequestedGeneration);
        Assert.AreEqual(0, app.Data.Plex.Deletes);
    }

    [TestMethod]
    public async Task DefaultItemPagesContainTwentyFiveAndRequireTheExactSnapshotBinding()
    {
        await using var app = new PublicNoticeWebFixture();
        await app.StartAsync();
        var (store, job, evidence, review) = await CleanupReviewResultsTests.PrepareAsync(app.Data, items: 30);
        Assert.IsTrue(await store.CompleteAsync(job, evidence, review, app.Data.Now, default));
        var route = $"api/v1/cleanup/batches/{job.BatchId}/review/items";
        using var first = await app.Admin.GetAsync(route + $"?revision={job.Revision}&generation={job.Generation}");
        Assert.AreEqual(HttpStatusCode.OK, first.StatusCode);
        var page = (await first.Content.ReadFromJsonAsync<CleanupReviewPage<CleanupReviewItem>>(ModelJson.Options))!;
        Assert.AreEqual(25, page.Items.Length);
        Assert.AreEqual(30, page.TotalCount);
        Assert.IsTrue(page.HasMore);
        using var stale = await app.Admin.GetAsync(route + $"?revision={job.Revision + 1}&generation={job.Generation}");
        Assert.AreEqual(HttpStatusCode.Conflict, stale.StatusCode, await stale.Content.ReadAsStringAsync());
        using var oversized = await app.Admin.GetAsync(route + $"?revision={job.Revision}&generation={job.Generation}&pageSize=101");
        Assert.AreEqual(HttpStatusCode.BadRequest, oversized.StatusCode);
    }

    [TestMethod]
    public async Task BackgroundReviewModalKeepsScopeVisibleAndUsesGenerationBoundPages()
    {
        if (Environment.GetEnvironmentVariable("LENSARR_BROWSER_TESTS") != "1" && TestContext.Properties["BrowserTests"]?.ToString() != "true")
        {
            Assert.Inconclusive("Opt in with tests/browser.runsettings after building frontend assets.");
        }

        await using var app = new PublicNoticeWebFixture();
        await app.StartAsync();
        var (store, job, evidence, review) = await CleanupReviewResultsTests.PrepareAsync(app.Data, items: 30, files: 30);
        Assert.IsTrue(await store.CompleteAsync(job, evidence, review, app.Data.Now, default));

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
        start.ArgumentList.Add(Path.Combine(repository, "tests/browser/cleanup-review-background.cjs"));
        start.Environment["LENSARR_TEST_URL"] = app.BaseUrl.TrimEnd('/');
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(120));
        TestContext.WriteLine(await output);
        TestContext.WriteLine(await error);
        Assert.AreEqual(0, process.ExitCode, await error);
        Assert.AreEqual(0, app.Data.Plex.Deletes);
    }
}
