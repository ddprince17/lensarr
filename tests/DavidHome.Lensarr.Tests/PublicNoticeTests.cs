using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class PublicNoticeTests
{
    [TestMethod]
    public async Task QueuePersistsOnlyProtectedBearersAndFullRecipientSnapshotsWithoutReissuingOnReplay()
    {
        await using var fixture = new TestFixture(applicationUrl: "https://local.test/lensarr");
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture);
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        var deliveries = await fixture.Store.ReadAllAsync<ReportDelivery>();
        var grants = await fixture.Store.ReadAllAsync<PublicNoticeGrant>();
        var items = await fixture.Store.ReadAllAsync<PublicNoticeItem>();
        Assert.AreEqual(2, deliveries.Length);
        Assert.AreEqual(2, grants.Length);
        Assert.AreEqual(30, items.Length);
        var hashes = new HashSet<string>();
        foreach (var delivery in deliveries)
        {
            var token = PublicNoticeTestPlan.Token(fixture, delivery);
            Assert.AreEqual(43, token.Length);
            Assert.IsTrue(hashes.Add(NoticeTokens.Hash(token)!));
            Assert.IsTrue(NoticeTokens.Equal(NoticeTokens.Hash(token)!, delivery.PublicNoticeGrantId!));
            Assert.IsFalse(ModelJson.Change(delivery).Json!.Contains(token, StringComparison.Ordinal));
            Assert.IsTrue(delivery.Html.Length == 0);
            Assert.IsTrue(fixture.NoticeProtection.ReadMail(delivery.NoticeContentCiphertext).Text.Contains("Showing 10 of 15 planned items.", StringComparison.Ordinal));
            Assert.IsNotNull(await fixture.PublicNotices.AccessAsync(token, default));
        }
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        var replay = await fixture.Store.ReadAllAsync<ReportDelivery>();
        Assert.AreEqual(2, (await fixture.Store.ReadAllAsync<PublicNoticeGrant>()).Length);
        Assert.IsTrue(deliveries.All(delivery => replay.Single(row => row.Id == delivery.Id).NoticeContentCiphertext == delivery.NoticeContentCiphertext));
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

    [TestMethod]
    public async Task GlobalSearchAndSignedPagingStayBoundToOneRecipientAndOneSearch()
    {
        await using var fixture = new TestFixture(applicationUrl: "https://local.test");
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture);
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        var deliveries = await fixture.Store.ReadAllAsync<ReportDelivery>();
        var token = PublicNoticeTestPlan.Token(fixture, deliveries[0]);
        var otherToken = PublicNoticeTestPlan.Token(fixture, deliveries[1]);
        var names = new HashSet<string>();
        string? cursor = null;
        do
        {
            var page = await fixture.PublicNotices.PageAsync(token, null, cursor, 4, default);
            Assert.AreEqual(15, page.Total);
            Assert.AreEqual(15, page.Matches);
            Assert.IsTrue(page.Items.Length <= 4);
            Assert.AreEqual(names.Count + 1, page.Start);
            foreach (var item in page.Items)
            {
                Assert.IsTrue(names.Add(item.Title));
            }
            cursor = page.NextCursor;
        }
        while (cursor is not null);
        Assert.AreEqual(15, names.Count);
        var filtered = await fixture.PublicNotices.PageAsync(token, "feature 00", null, 3, default);
        Assert.AreEqual(10, filtered.Matches);
        Assert.AreEqual(3, filtered.Items.Length);
        Assert.IsNotNull(filtered.NextCursor);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.PublicNotices.PageAsync(otherToken, "feature 00", filtered.NextCursor, 3, default));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.PublicNotices.PageAsync(token, "feature 01", filtered.NextCursor, 3, default));
        var badCursor = filtered.NextCursor[..(filtered.NextCursor.Length / 2)] + "!" + filtered.NextCursor[(filtered.NextCursor.Length / 2 + 1)..];
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.PublicNotices.PageAsync(token, "feature 00", badCursor, 3, default));
        Assert.AreEqual(0, (await fixture.PublicNotices.PageAsync(token, "\" OR NOT *", null, 10, default)).Matches);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.PublicNotices.PageAsync(token, null, null, 51, default));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.PublicNotices.PageAsync(token, new string('a', 201), null, 10, default));
        var tampered = token[..^1] + (token[^1] == 'A' ? 'B' : 'A');
        Assert.IsNull(await fixture.PublicNotices.AccessAsync(tampered, default));
        Assert.IsNull(await fixture.PublicNotices.AccessAsync("invalid", default));
    }

    [TestMethod]
    public async Task NoticesAndWaitingUseTheActualCapturedDeadlineEvenWithoutABackgroundTick()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock, applicationUrl: "https://local.test");
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture);
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        var deliveries = await fixture.Store.ReadAllAsync<ReportDelivery>();
        var token = PublicNoticeTestPlan.Token(fixture, deliveries[0]);
        var delayed = deliveries[1] with { Status = DeliveryStatus.Failed };
        await fixture.Store.WriteAsync(delayed);
        await fixture.Reports.SendQueuedAsync(default);
        clock.Now = clock.Now.AddDays(20);
        Assert.IsNotNull(await fixture.PublicNotices.AccessAsync(token, default), "No wait deadline exists until every captured recipient is informed.");
        Assert.IsNull((await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.DeleteAfter);
        await fixture.Store.WriteAsync(new AppSettings { NoticeDays = 300, Smtp = new SmtpSettings { Host = "smtp.example.test" } });
        await fixture.Reports.RetryAsync(delayed.Id, "admin", default);
        await fixture.Reports.SendQueuedAsync(default);
        var waiting = (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!;
        Assert.AreEqual(BatchStatus.Waiting, waiting.Status);
        Assert.AreEqual(clock.Now.AddDays(2), waiting.DeleteAfter);
        Assert.IsNotNull(await fixture.PublicNotices.AccessAsync(token, default));
        clock.Now = waiting.DeleteAfter!.Value.AddTicks(-1);
        Assert.IsNotNull(await fixture.PublicNotices.AccessAsync(token, default));
        clock.Now = waiting.DeleteAfter.Value;
        Assert.IsNull(await fixture.PublicNotices.AccessAsync(token, default));
        Assert.AreEqual(BatchStatus.Waiting, (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.Status);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.PublicNotices.PageAsync(token, null, null, 10, default));
    }

    [DataTestMethod]
    [DataRow(0)]
    [DataRow(1)]
    public async Task ExternalConfirmationStartsTheCapturedWaitAndZeroDaysExpiresImmediately(int days)
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock, applicationUrl: "https://local.test");
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, days: days);
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        var token = PublicNoticeTestPlan.Token(fixture, (await fixture.Store.ReadAllAsync<ReportDelivery>())[0]);
        clock.Now = clock.Now.AddDays(5);
        Assert.IsNotNull(await fixture.PublicNotices.AccessAsync(token, default));
        await fixture.Workflow.ConfirmNoticesAsync(batch.Id, "admin", default);
        Assert.AreEqual(clock.Now.AddDays(days), (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.DeleteAfter);
        Assert.AreEqual(days > 0, await fixture.PublicNotices.AccessAsync(token, default) is not null);
    }

    [DataTestMethod]
    [DataRow("revision")]
    [DataRow("cancel")]
    [DataRow("phase")]
    [DataRow("preference")]
    public async Task InvalidatedCapabilitiesNeverResurrectWhenOldFieldsAreRestored(string reason)
    {
        await using var fixture = new TestFixture(applicationUrl: "https://local.test");
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture);
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        var delivery = (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single(row => row.PersonId == "first");
        var token = PublicNoticeTestPlan.Token(fixture, delivery);
        var person = (await fixture.Store.ReadAsync<Person>("first"))!;
        if (reason == "preference")
        {
            await fixture.Store.WriteAsync(person with { ReportEnabled = false });
            Assert.IsNull(await fixture.PublicNotices.AccessAsync(token, default));
            await fixture.Store.WriteAsync(person);
        }
        else
        {
            var changed = reason switch
            {
                "revision" => batch with { Revision = batch.Revision + 1 },
                "cancel" => batch with { CancellationRequestedAt = DateTimeOffset.UtcNow },
                _ => batch with { Status = BatchStatus.Ready }
            };
            await fixture.Store.WriteAsync(changed);
            Assert.IsNull(await fixture.PublicNotices.AccessAsync(token, default));
            await fixture.Store.WriteAsync(batch);
        }
        Assert.IsNull(await fixture.PublicNotices.AccessAsync(token, default));
    }

    [TestMethod]
    public async Task CanonicalCancellationRevokesBeforeTheDeferredBatchStateChanges()
    {
        await using var fixture = new TestFixture(applicationUrl: "https://local.test");
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture);
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        var token = PublicNoticeTestPlan.Token(fixture, (await fixture.Store.ReadAllAsync<ReportDelivery>())[0]);
        await fixture.Workflow.CancelAsync(batch.Id, "admin", default);
        Assert.AreEqual(BatchStatus.Notices, (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.Status);
        Assert.IsNotNull(await fixture.Store.ReadAsync<CleanupCancellation>(batch.Id));
        Assert.IsNull(await fixture.PublicNotices.AccessAsync(token, default));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.PublicNotices.PageAsync(token, null, null, 10, default));
    }

    [TestMethod]
    public async Task OverflowRenderingFailureDoesNotCommitAnyGrantItemsOrDelivery()
    {
        await using var fixture = new TestFixture(applicationUrl: "https://local.test");
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture);
        fixture.Renderer.FailureCall = 2;
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => fixture.Reports.QueueAsync(batch.Id, "admin", default));
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Length);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<PublicNoticeGrant>()).Length);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<PublicNoticeItem>()).Length);
        Assert.AreEqual(0, fixture.Sender.Calls);
    }
}
