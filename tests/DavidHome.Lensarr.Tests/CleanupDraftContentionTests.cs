using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class CleanupDraftContentionTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    [DataRow("unchanged")]
    [DataRow("fingerprint")]
    [DataRow("protection")]
    public async Task CanonicalImportWriterReturnsRetryableDraftFailureWithoutClaimsOrAuditAndExplicitRetryRevalidates(string change)
    {
        await using var app = new PublicNoticeWebFixture();
        await app.StartAsync();
        var scopes = await CleanupPlanOwnershipTests.ScopesAsync(app.Data, 2);
        var input = new
        {
            name = "Two selected titles",
            policy = new CleanupPolicy { IncludeNeverPlayed = true },
            itemKeys = scopes.Select(scope => scope.Key).ToArray(),
            scopeFingerprints = scopes.ToDictionary(scope => scope.Key, scope => scope.Fingerprint)
        };
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var progress = new RecordingWriteProgress(value =>
        {
            if (value.Stage == StorageWriteStage.Canonical && value.RecordsProcessed == 256)
            {
                entered.Set();
                Assert.IsTrue(release.Wait(TimeSpan.FromSeconds(15)), "Held canonical writer was never released.");
            }
        });
        var changes = Enumerable.Range(0, 512).Select(index => ModelJson.Change(app.Data.Movie("plex", "unrelated-" + index, "unrelated-" + index))).ToList();
        if (change == "fingerprint")
        {
            changes.Add(ModelJson.Change(scopes[0].Sources[0] with { Files = [new MediaFile("/movies/moved/movie.mkv", 1000)] }));
        }
        else if (change == "protection")
        {
            changes.Add(ModelJson.Change(new Protection { ItemKey = scopes[0].Key, Name = "Imported safeguard" }));
        }
        var saving = Task.Run(() => app.Data.Store.CommitWithProgressAsync(changes, progress));
        try
        {
            Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(5)));
            var timer = Stopwatch.StartNew();
            using var response = await app.PostAsync("api/v1/cleanup/batches", input).WaitAsync(TimeSpan.FromSeconds(5));
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            TestContext.WriteLine($"Held canonical import writer: POST HTTP{(int)response.StatusCode}, {timer.Elapsed.TotalMilliseconds:F1}ms; savingCompleted={saving.IsCompleted}");
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, response.StatusCode, body.ToString());
            StringAssert.Contains(body.GetProperty("error").GetString(), "No draft was created");
            Assert.IsFalse(saving.IsCompleted);
            Assert.AreEqual(0, (await app.Data.Store.ReadAllAsync<CleanupBatch>()).Length);
            Assert.AreEqual(0, (await app.Data.Store.ReadAllAsync<AuditEntry>()).Count(row => row.Action == "batch.created"));
            Assert.AreEqual(0, (await app.Data.Ownership.CheckAsync(scopes, default)).Length);
        }
        finally
        {
            release.Set();
            await saving.WaitAsync(TimeSpan.FromSeconds(10));
        }
        using var retry = await app.PostAsync("api/v1/cleanup/batches", input);
        if (change != "unchanged")
        {
            Assert.AreEqual(HttpStatusCode.Conflict, retry.StatusCode, await retry.Content.ReadAsStringAsync());
            Assert.AreEqual(0, (await app.Data.Store.ReadAllAsync<CleanupBatch>()).Length);
            Assert.AreEqual(0, (await app.Data.Store.ReadAllAsync<AuditEntry>()).Count(row => row.Action == "batch.created"));
            Assert.AreEqual(0, (await app.Data.Ownership.CheckAsync(scopes, default)).Length);
            return;
        }
        Assert.AreEqual(HttpStatusCode.OK, retry.StatusCode, await retry.Content.ReadAsStringAsync());
        Assert.AreEqual(2, (await app.Data.Store.ReadAllAsync<CleanupBatch>()).Single().Targets.Count);
        Assert.AreEqual(1, (await app.Data.Store.ReadAllAsync<AuditEntry>()).Count(row => row.Action == "batch.created"));
        using var duplicate = await app.PostAsync("api/v1/cleanup/batches", input);
        Assert.AreEqual(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.AreEqual(1, (await app.Data.Store.ReadAllAsync<CleanupBatch>()).Length);
        Assert.AreEqual(0, app.Data.Plex.Deletes + app.Data.Jellyfin.Deletes + app.Data.Sender.Calls);
    }
    [TestMethod]
    public async Task TwoTitleDraftHttpReportsColdAndRepeatCommitAndFollowUpSeparately()
    {
        Assert.IsFalse(Debugger.IsAttached);
        await using var app = new PublicNoticeWebFixture();
        await app.StartAsync();
        var scopes = await CleanupPlanOwnershipTests.ScopesAsync(app.Data, 2);
        foreach (var temperature in new[] { "cold", "repeat" })
        {
            var timer = Stopwatch.StartNew();
            using var response = await app.PostAsync("api/v1/cleanup/batches", new
            {
                name = "Two-title timing",
                policy = new CleanupPolicy { IncludeNeverPlayed = true },
                itemKeys = scopes.Select(scope => scope.Key).ToArray(),
                scopeFingerprints = scopes.ToDictionary(scope => scope.Key, scope => scope.Fingerprint)
            });
            var body = await response.Content.ReadAsByteArrayAsync();
            var postMs = timer.Elapsed.TotalMilliseconds;
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            using var summary = await app.Admin.GetAsync("api/v1/cleanup/summary");
            summary.EnsureSuccessStatusCode();
            using var listing = await app.Admin.GetAsync("api/v1/cleanup/batches?summaries=true&activity=active&pageSize=24");
            listing.EnsureSuccessStatusCode();
            TestContext.WriteLine($"Two-title normal HTTP {temperature}: POST={postMs:F1}ms, POST+summary+listing={timer.Elapsed.TotalMilliseconds:F1}ms, payload={body.Length}B, debugger={Debugger.IsAttached}");
            var batch = (await app.Data.Store.ReadAllAsync<CleanupBatch>()).Single(row => row.Status == BatchStatus.Draft);
            batch.Status = BatchStatus.Cancelled;
            await app.Data.Store.WriteAsync(batch);
        }
        Assert.AreEqual(0, app.Data.Plex.Deletes + app.Data.Jellyfin.Deletes + app.Data.Sender.Calls);
    }

}
