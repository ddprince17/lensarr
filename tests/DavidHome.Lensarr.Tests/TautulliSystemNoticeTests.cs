using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class TautulliSystemNoticeTests
{
    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ClassificationRevokesOnlyAffectedPrivateReadsAndRetainsBlockingCapturedObligations(bool alreadyAccepted)
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow.AddMonths(3));
        await using var fixture = new TestFixture(clock, applicationUrl: "https://synthetic.test/lensarr");
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture);
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        var deliveries = await fixture.Store.ReadAllAsync<ReportDelivery>();
        var affected = deliveries.Single(delivery => delivery.PersonId == "first");
        var genuine = deliveries.Single(delivery => delivery.PersonId == "second");
        var affectedToken = PublicNoticeTestPlan.Token(fixture, affected);
        var genuineToken = PublicNoticeTestPlan.Token(fixture, genuine);
        if (alreadyAccepted)
        {
            await fixture.Store.WriteAsync(affected with { Status = DeliveryStatus.Accepted, SentAt = clock.GetUtcNow() });
        }
        Assert.IsNotNull(await fixture.PublicNotices.AccessAsync(affectedToken, default));
        var plex = (await fixture.Store.ReadAsync<Connection>("plex"))!;
        await fixture.Store.WriteManyAsync([
            plex with { ServerIdentity = "pms" },
            fixture.Connection("tautulli", ProviderKind.Tautulli) with { MediaServerConnectionId = "plex" }
        ]);
        await fixture.Store.WriteManyAsync([
            new ExternalUser { Id = Identity.For("tautulli", "0"), ConnectionId = "tautulli", ExternalId = "0", PersonId = "first", Name = "Local" },
            new ExternalUser { Id = "genuine", ConnectionId = "plex", ExternalId = "42", PersonId = "second", Name = "Second" }
        ]);
        fixture.Tautulli.Snapshot = new()
        {
            Probe = new("pms", "1", [], []),
            Users = [new ExternalUser { Id = Identity.For("tautulli", "0"), ConnectionId = "tautulli", ExternalId = "0", Name = "Renamed viewer" }]
        };
        clock.Now = clock.Now.AddMinutes(1);
        await fixture.Sync.RefreshConnectionAsync("tautulli", "admin", default);
        var retired = (await fixture.Store.ReadAsync<Person>("first"))!;
        Assert.AreEqual(clock.GetUtcNow(), retired.SystemIdentityInvalidatedAt);
        Assert.IsNull(await fixture.PublicNotices.AccessAsync(affectedToken, default));
        Assert.IsNotNull(await fixture.PublicNotices.AccessAsync(genuineToken, default));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.PublicNotices.PageAsync(affectedToken, null, null, 10, default));
        Assert.AreEqual(0, (await fixture.Queries.ReportsAsync(batch.Id, new(), "first")).Items.Length);
        await fixture.Reports.SendQueuedAsync(default);
        Assert.AreEqual(1, fixture.Sender.Calls, "The genuine frozen recipient still sends; the system identity is never replayed.");
        Assert.AreEqual(alreadyAccepted ? DeliveryStatus.Accepted : DeliveryStatus.Failed,
            (await fixture.Store.ReadAsync<ReportDelivery>(affected.Id))!.Status);
        Assert.AreEqual(DeliveryStatus.Accepted, (await fixture.Store.ReadAsync<ReportDelivery>(genuine.Id))!.Status);
        var current = (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!;
        CollectionAssert.AreEquivalent(batch.NoticeRecipientIds, current.NoticeRecipientIds);
        Assert.AreEqual(BatchStatus.Notices, current.Status);
        Assert.IsNull(current.NoticesCompletedAt);
        Assert.IsNull(current.DeleteAfter);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Workflow.ConfirmNoticesAsync(batch.Id, "admin", default));

        await fixture.Store.WriteAsync(new Person { Id = "third", Name = "Independent real profile" });
        await fixture.Store.WriteAsync(new ExternalUser { Id = "real-first", ConnectionId = "plex", ExternalId = "84", PersonId = "third", Name = "Real first" });
        var links = new PersonAccountService(fixture.Store, fixture.Gate, clock);
        await links.LinkAsync("real-first", "first", "third", "admin", default);
        Assert.IsFalse((await fixture.Store.ReadAsync<Person>("first"))!.IsSystemIdentity);
        Assert.IsNull(await fixture.PublicNotices.AccessAsync(affectedToken, default), "Restored visibility must not revive the old private capability.");
        Assert.IsNotNull(await fixture.PublicNotices.AccessAsync(genuineToken, default));
        var originalMail = (await fixture.Store.ReadAllAsync<ReportDelivery>()).Select(ModelJson.Change).ToArray();
        var repeat = await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        Assert.AreEqual(0, repeat.Queued);
        CollectionAssert.AreEqual(originalMail, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Select(ModelJson.Change).ToArray());
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Workflow.ConfirmNoticesAsync(batch.Id, "admin", default));

        current.Status = BatchStatus.Waiting;
        current.NoticesCompletedAt = clock.GetUtcNow().AddDays(-3);
        current.DeleteAfter = clock.GetUtcNow().AddDays(-1);
        await fixture.Store.WriteAsync(current);
        await fixture.Lifecycle.ProcessAsync(default);
        Assert.AreEqual(BatchStatus.Waiting, (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.Status);
        current.Status = BatchStatus.Ready;
        await fixture.Store.WriteAsync(current);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.PrepareCleanupReviewAsync(batch.Id, default));
        current.Status = BatchStatus.Queued;
        current.ExecutionReviewId = "old-review";
        current.ExecutionConfirmedAt = clock.GetUtcNow();
        await fixture.Store.WriteAsync(current);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Cleanup.ExecuteAsync(batch.Id, "admin", default));
        Assert.AreEqual(0, fixture.Plex.Deletes);
        Assert.AreEqual(0, fixture.Plex.Unmonitors);
        CollectionAssert.AreEquivalent(batch.NoticeRecipientIds, (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.NoticeRecipientIds);
        await fixture.Workflow.CancelAsync(batch.Id, "admin", default);
        await fixture.Lifecycle.ProcessAsync(default);
        clock.Now = clock.Now.AddMinutes(1);
        var catalog = await fixture.Catalog.ReadAsync();
        var next = await fixture.Cleanup.CreateAsync("New reviewed revision", new() { IncludeNeverPlayed = true },
            catalog.Titles.Select(title => title.Key).ToArray(), "admin", default);
        await fixture.Workflow.StartNoticesAsync(next.Id, "admin", default);
        await fixture.Reports.QueueAsync(next.Id, "admin", default);
        var replacement = (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single(delivery => delivery.BatchId == next.Id && delivery.PersonId == "first");
        Assert.IsNotNull(await fixture.PublicNotices.AccessAsync(PublicNoticeTestPlan.Token(fixture, replacement), default));
        Assert.AreEqual(1, fixture.Sender.Calls);
    }
    [TestMethod]
    public async Task FreshRecipientCaptureUsesProviderProofEvenBeforeAnOldAccountHasMarkers()
    {
        await using var fixture = new TestFixture(applicationUrl: "https://synthetic.test");
        await fixture.InitializeAsync();
        var old = await PublicNoticeTestPlan.CreateAsync(fixture);
        await fixture.Workflow.CancelAsync(old.Id, "admin", default);
        await fixture.Lifecycle.ProcessAsync(default);
        await fixture.Store.WriteAsync(fixture.Connection("tautulli", ProviderKind.Tautulli) with { MediaServerConnectionId = "plex" });
        await fixture.Store.WriteAsync(new ExternalUser { Id = "old-zero", ConnectionId = "tautulli", ExternalId = "0", PersonId = "first", Name = "Renamed" });
        var catalog = await fixture.Catalog.ReadAsync();
        var fresh = await fixture.Cleanup.CreateAsync("Fresh recipients", new() { IncludeNeverPlayed = true },
            catalog.Titles.Select(title => title.Key).ToArray(), "admin", default);
        fresh = await fixture.Workflow.StartNoticesAsync(fresh.Id, "admin", default);
        CollectionAssert.AreEqual(new[] { "second" }, fresh.NoticeRecipientIds);
        await fixture.Reports.QueueAsync(fresh.Id, "admin", default);
        Assert.AreEqual("second", (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single().PersonId);
        Assert.IsFalse((await fixture.Store.ReadAsync<Person>("first"))!.IsSystemIdentity, "Selection is read-only; ordinary reconciliation owns persisted classification.");
    }

}
