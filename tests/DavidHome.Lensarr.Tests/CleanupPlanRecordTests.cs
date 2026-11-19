using System.Diagnostics;
using System.Text.Json;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class CleanupPlanRecordTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task CompactHeadersAndFrozenPagesPreserveHistoricalRecordsWithoutFullTargetPayloads()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = CleanupPlanRecordsFixture.Batch(status: BatchStatus.Completed);
        await fixture.Store.WriteAsync(batch);
        var watch = Stopwatch.StartNew();
        var headers = await fixture.Listings.ReadAsync<CleanupPlanSummary>(new() { Activity = "history" });
        var queryMs = watch.Elapsed.TotalMilliseconds;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(headers, ModelJson.Options);
        var serializationMs = watch.Elapsed.TotalMilliseconds - queryMs;
        var summary = headers.Items.Single();
        Assert.AreEqual(441, summary.TargetCount);
        Assert.AreEqual(1298000L, summary.TotalEstimatedBytes);
        Assert.AreEqual(898, batch.Targets.Sum(target => target.EpisodeSourceItemIds.Length));
        Assert.AreEqual(0, summary.Targets.Count);
        Assert.IsTrue(summary.HasAttemptedActions);
        Assert.IsTrue(summary.HasUncertainTargets);
        Assert.IsTrue(bytes.Length < 6000, "Collapsed plan payload must not contain frozen target arrays.");
        var first = await fixture.Listings.CleanupTargetsAsync(batch.Id, batch.Revision, summary.RecordsVersion, new(), default);
        Assert.AreEqual(24, first.Items.Length);
        Assert.AreEqual(batch.Targets[0].Title, first.Items[0].Title);
        CollectionAssert.AreEqual(batch.Targets[0].EpisodeLabels, first.Items[0].EpisodeLabels);
        var seen = first.Items.Select(target => target.ItemKey).ToList();
        var next = first.NextCursor;
        while (next is not null)
        {
            var page = await fixture.Listings.CleanupTargetsAsync(batch.Id, batch.Revision, summary.RecordsVersion, new() { Cursor = next }, default);
            seen.AddRange(page.Items.Select(target => target.ItemKey));
            next = page.NextCursor;
        }
        CollectionAssert.AreEqual(batch.Targets.Select(target => target.ItemKey).ToArray(), seen.ToArray());
        var found = await fixture.Listings.CleanupTargetsAsync(batch.Id, batch.Revision, summary.RecordsVersion, new() { Search = "title 440" }, default);
        Assert.AreEqual(batch.Targets[440].Reason, found.Items.Single().Reason);
        Assert.AreEqual(batch.Targets[440].Actions.Single().Result, found.Items.Single().Actions.Single().Result);
        Assert.AreEqual(0, (await fixture.Listings.CleanupTargetsAsync(batch.Id, batch.Revision, summary.RecordsVersion, new() { Search = "absent" }, default)).Items.Length);
        Assert.AreEqual(24, (await fixture.Listings.CleanupTargetsAsync(batch.Id, batch.Revision, summary.RecordsVersion, new() { Search = "" }, default)).Items.Length);
        Assert.AreEqual(batch.Targets[440].ItemKey, (await fixture.Listings.CleanupTargetsAsync(batch.Id, batch.Revision, summary.RecordsVersion, new() { Search = "été" }, default)).Items.Single().ItemKey);
        var legacy = await fixture.Listings.ReadAsync<CleanupBatch>(new());
        Assert.AreEqual(441, legacy.Items.Single().Targets.Count, "The existing full API remains available to other callers.");
        TestContext.WriteLine(JsonSerializer.Serialize(new { queryMs, serializationMs, headerBytes = bytes.Length, fullBytes = JsonSerializer.SerializeToUtf8Bytes(legacy, ModelJson.Options).Length, pageBytes = JsonSerializer.SerializeToUtf8Bytes(first, ModelJson.Options).Length }));
    }

    [TestMethod]
    public async Task TargetCursorsCannotCrossPlansQueriesRevisionsOrRecordUpdates()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = CleanupPlanRecordsFixture.Batch();
        await fixture.Store.WriteAsync(batch);
        await fixture.Store.WriteAsync(CleanupPlanRecordsFixture.Batch("other"));
        var summary = (await fixture.Listings.ReadAsync<CleanupPlanSummary>(new() { Search = batch.Name })).Items.Single();
        var first = await fixture.Listings.CleanupTargetsAsync(batch.Id, 3, summary.RecordsVersion, new(), default);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Listings.CleanupTargetsAsync("other", 3, null, new() { Cursor = first.NextCursor }, default));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Listings.CleanupTargetsAsync(batch.Id, 3, null, new() { Search = "440", Cursor = first.NextCursor }, default));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Listings.CleanupTargetsAsync(batch.Id, 2, null, new(), default));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Listings.CleanupTargetsAsync("missing", 3, null, new(), default));
        batch.Targets[0].Result = "Updated original outcome";
        await fixture.Store.WriteAsync(batch);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Listings.CleanupTargetsAsync(batch.Id, 3, summary.RecordsVersion, new() { Cursor = first.NextCursor }, default));
    }
}
