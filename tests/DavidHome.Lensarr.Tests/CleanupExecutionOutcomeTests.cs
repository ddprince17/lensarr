using System.Net;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class CleanupExecutionOutcomeTests
{
    [TestMethod]
    [DataRow(ProviderKind.Plex, false)]
    [DataRow(ProviderKind.Jellyfin, false)]
    [DataRow(ProviderKind.Plex, true)]
    public async Task PreflightHttp400RecordsActualProviderWithoutClaimingAnyMutation(ProviderKind failing, bool transportError)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(new AppSettings { NoticeDays = 0 });
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        await fixture.Store.WriteAsync(fixture.Connection("jf", ProviderKind.Jellyfin));
        var plex = fixture.Movie("plex");
        var jellyfin = fixture.Movie("jf") with { Files = plex.Files };
        await fixture.SeedAsync(plex, jellyfin);
        fixture.Plex.Snapshot = new() { CatalogComplete = true, Items = [plex] };
        fixture.Jellyfin.Snapshot = new() { CatalogComplete = true, Items = [jellyfin] };
        fixture.Plex.Verified = [plex];
        fixture.Jellyfin.Verified = [jellyfin];
        var key = (await fixture.Catalog.ReadAsync()).Titles.Single().Key;
        var batch = await fixture.Cleanup.CreateAsync("HTTP failure", new() { IncludeNeverPlayed = true }, [key], "admin", default);
        await fixture.Workflow.StartNoticesAsync(batch.Id, "admin", default);
        await fixture.Workflow.ConfirmNoticesAsync(batch.Id, "admin", default);
        await fixture.PrepareExecutionAsync(batch.Id);
        var connector = failing == ProviderKind.Plex ? fixture.Plex : fixture.Jellyfin;
        connector.VerificationFailure = transportError
            ? new HttpRequestException("https://user:private-password@provider.test/items?api_key=private-token", null, HttpStatusCode.BadRequest)
            : new ProviderHttpException(HttpStatusCode.BadRequest);
        await fixture.Cleanup.ExecuteAsync(batch.Id, "admin", default);
        var result = (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!;
        var target = result.Targets.Single();
        Assert.AreEqual(BatchStatus.Completed, result.Status, "Lifecycle completion is separate from successful changes.");
        Assert.AreEqual(TargetStatus.Skipped, target.Status);
        Assert.AreEqual(failing, target.ExecutionFailure!.Provider);
        Assert.AreEqual(400, target.ExecutionFailure.HttpStatus);
        Assert.AreEqual("Inventory verification", target.ExecutionFailure.Phase);
        Assert.AreEqual(failing == ProviderKind.Plex ? "plex" : "jf", target.ExecutionFailure.ConnectionId);
        Assert.IsNull(target.AttemptedAt);
        var storedDetail = System.Text.Json.JsonSerializer.Serialize(target, ModelJson.Options);
        Assert.IsFalse(storedDetail.Contains("private-token", StringComparison.Ordinal));
        Assert.IsFalse(storedDetail.Contains("private-password", StringComparison.Ordinal));
        Assert.IsTrue(target.Actions.All(action => action.AttemptedAt is null && action.Status == "skipped"));
        Assert.AreEqual(0, fixture.Plex.Deletes + fixture.Jellyfin.Deletes + fixture.Sonarr.Unmonitors + fixture.Radarr.Unmonitors);
        StringAssert.Contains(target.Result!, "No media changes were confirmed");
        var header = (await fixture.Listings.ReadAsync<CleanupPlanSummary>(new() { Activity = "history" })).Items.Single();
        Assert.AreEqual(target.Title, header.SingleTargetTitle);
        Assert.AreEqual(target.Result, header.SingleTargetIssue);
        Assert.AreEqual(0, header.Targets.Count);
        Assert.AreEqual(0, header.ChangedTargetCount);
        Assert.AreEqual(0, header.DeletedTargetCount);
        Assert.AreEqual(1, header.SkippedTargetCount);
        Assert.AreEqual(0, header.UncertainTargetCount);
    }

    [TestMethod]
    public async Task MutationHttpFailureRetainsUncertaintyAndConfirmedMonitoringChange()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(new AppSettings { NoticeDays = 0 });
        await fixture.Store.WriteAsync(fixture.Connection("plex") with { UnmonitorBeforeDelete = true });
        await fixture.Store.WriteAsync(fixture.Connection("radarr", ProviderKind.Radarr) with { MediaServerConnectionId = "plex" });
        var item = fixture.Movie("plex");
        await fixture.SeedAsync(item);
        fixture.Plex.Snapshot = new() { CatalogComplete = true, Items = [item] };
        fixture.Plex.Verified = [item];
        var key = (await fixture.Catalog.ReadAsync()).Titles.Single().Key;
        var batch = await fixture.Cleanup.CreateAsync("Partial HTTP failure", new() { IncludeNeverPlayed = true }, [key], "admin", default);
        await fixture.Workflow.StartNoticesAsync(batch.Id, "admin", default);
        await fixture.Workflow.ConfirmNoticesAsync(batch.Id, "admin", default);
        await fixture.PrepareExecutionAsync(batch.Id);
        fixture.Plex.DeleteFailure = new ProviderHttpException(HttpStatusCode.BadRequest);
        await fixture.Cleanup.ExecuteAsync(batch.Id, "admin", default);
        var target = (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.Targets.Single();
        Assert.AreEqual(TargetStatus.Uncertain, target.Status);
        Assert.AreEqual("File deletion", target.ExecutionFailure!.Phase);
        Assert.AreEqual(ProviderKind.Plex, target.ExecutionFailure.Provider);
        Assert.AreEqual(400, target.ExecutionFailure.HttpStatus);
        Assert.AreEqual(1, fixture.Plex.Deletes);
        Assert.AreEqual(1, fixture.Radarr.Unmonitors);
        var header = (await fixture.Listings.ReadAsync<CleanupPlanSummary>(new() { Activity = "history" })).Items.Single();
        Assert.AreEqual(0, header.DeletedTargetCount);
        Assert.AreEqual(1, header.ChangedTargetCount);
        Assert.AreEqual(1, header.MonitoringSucceededCount);
        Assert.AreEqual(1, header.UncertainTargetCount);
        Assert.AreEqual(target.Result, header.SingleTargetIssue);
        StringAssert.Contains(target.Result!, "outcome is uncertain");
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.ExecuteReviewedAsync(batch.Id, "admin", default));
        Assert.AreEqual(1, fixture.Plex.Deletes);
    }

    [TestMethod]
    public async Task SummaryReadsLegacySuccessPartialAndUnknownOutcomesWithoutRewritingRecords()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = new CleanupBatch
        {
            Id = "legacy-outcome",
            Status = BatchStatus.Completed,
            Targets =
            [
                new() { ItemKey = "deleted", Status = TargetStatus.Deleted },
                new() { ItemKey = "partial", Status = TargetStatus.Skipped, DeletedSourceItemIds = ["source"] },
                new() { ItemKey = "unknown", Status = TargetStatus.Failed, AttemptedAt = fixture.Now },
                new() { ItemKey = "skipped", Status = TargetStatus.Skipped }
            ]
        };
        await fixture.Store.WriteAsync(batch);
        var header = (await fixture.Listings.ReadAsync<CleanupPlanSummary>(new() { Activity = "history" })).Items.Single();
        Assert.IsNull(header.SingleTargetTitle);
        Assert.IsNull(header.SingleTargetIssue);
        Assert.AreEqual(2, header.DeletedTargetCount);
        Assert.AreEqual(2, header.ChangedTargetCount);
        Assert.AreEqual(1, header.CompletedTargetCount);
        Assert.AreEqual(2, header.SkippedTargetCount);
        Assert.AreEqual(1, header.FailedTargetCount);
        Assert.AreEqual(1, header.UncertainTargetCount);
        Assert.AreEqual(0, header.Targets.Count);
        Assert.IsTrue((await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.Targets.All(target => target.ExecutionFailure is null));
    }
}
