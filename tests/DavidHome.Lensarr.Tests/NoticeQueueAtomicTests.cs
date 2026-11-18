using System.Text.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class NoticeQueueAtomicTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task StaleSecondProcessPreparationCannotOverwriteAClaimedSendingEnvelopeOrMintOrphanCapabilities()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1, secondRecipient: false);
        var rendering = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var renderRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var renderer = new FakeReportRenderer
        {
            BeforeRender = () =>
            {
                rendering.TrySetResult();
                return renderRelease.Task;
            }
        };
        await using var secondProcess = new NoticeQueueProcess(fixture, renderer);
        Assert.AreNotSame(fixture.Store, secondProcess.Store);
        Assert.AreNotSame(fixture.Gate, secondProcess.Gate);
        var secondQueue = secondProcess.Reports.QueueAsync(batch.Id, "second-administrator", default);
        var smtpEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var smtpRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? sending = null;
        try
        {
            await rendering.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await fixture.Reports.QueueAsync(batch.Id, "first-administrator", default);
            fixture.Sender.Send = ct =>
            {
                smtpEntered.TrySetResult();
                return smtpRelease.Task.WaitAsync(ct);
            };
            sending = fixture.Reports.SendQueuedAsync(default);
            await smtpEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var claimed = (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single();
            Assert.AreEqual(DeliveryStatus.Sending, claimed.Status);
            Assert.AreEqual(1, claimed.SmtpAttemptCount);
            Assert.IsNotNull(claimed.SmtpClaimId);
            var grants = JsonSerializer.Serialize(await fixture.Store.ReadAllAsync<PublicNoticeGrant>(), ModelJson.Options);
            var items = JsonSerializer.Serialize(await fixture.Store.ReadAllAsync<PublicNoticeItem>(), ModelJson.Options);
            renderRelease.TrySetResult();
            ReportingException? conflict = null;
            try
            {
                await secondQueue;
            }
            catch (ReportingException exception)
            {
                conflict = exception;
            }
            var current = (await fixture.Store.ReadAsync<ReportDelivery>(claimed.Id))!;
            TestContext.WriteLine(JsonSerializer.Serialize(new { Before = claimed.Status, BeforeAttempts = claimed.SmtpAttemptCount, After = current.Status, AfterAttempts = current.SmtpAttemptCount, Conflict = conflict?.StatusCode }));
            Assert.IsNotNull(conflict, "Stale preparation must reject rather than overwrite a claim owned by another process.");
            Assert.AreEqual(409, conflict.StatusCode);
            Assert.IsTrue(ModelJson.Change(claimed).Json == ModelJson.Change(current).Json, "No claim, attempt history or immutable envelope can be reset.");
            Assert.IsTrue(grants == JsonSerializer.Serialize(await fixture.Store.ReadAllAsync<PublicNoticeGrant>(), ModelJson.Options));
            Assert.IsTrue(items == JsonSerializer.Serialize(await fixture.Store.ReadAllAsync<PublicNoticeItem>(), ModelJson.Options));
            Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "reports.queued"));
        }
        finally
        {
            renderRelease.TrySetResult();
            smtpRelease.TrySetResult();
            if (sending is not null)
            {
                await sending.WaitAsync(TimeSpan.FromSeconds(5));
            }
        }
        Assert.AreEqual(1, fixture.Sender.Calls);
        Assert.AreEqual(DeliveryStatus.Accepted, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single().Status);
    }
    [DataTestMethod]
    [DataRow("settings")]
    [DataRow("revision")]
    [DataRow("cancel")]
    [DataRow("privacy")]
    [DataRow("withdrawal")]
    [DataRow("source")]
    [DataRow("identity")]
    public async Task GateFreeRenderingKeepsGlobalConflictsAtomicAndHoldsOnlyRecipientLocalChanges(string change)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1);
        var rendering = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var process = new NoticeQueueProcess(fixture, new FakeReportRenderer
        {
            BeforeRender = () =>
            {
                rendering.TrySetResult();
                return release.Task;
            }
        });
        var queue = process.Reports.QueueAsync(batch.Id, "administrator", default);
        try
        {
            await rendering.Task.WaitAsync(TimeSpan.FromSeconds(5));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            using (await process.Gate.EnterAsync(timeout.Token))
            {
                // Rendering must not own either semaphore, even for another operation in the same process.
            }
            if (change == "settings")
            {
                var settings = (await fixture.Store.ReadAsync<AppSettings>("settings"))!;
                await fixture.Store.WriteAsync(settings with { ApplicationUrl = "https://changed.example.test" });
            }
            else if (change == "revision")
            {
                await fixture.Store.WriteAsync(batch with { Revision = batch.Revision + 1 });
            }
            else if (change == "cancel")
            {
                await fixture.Workflow.CancelAsync(batch.Id, "administrator", default);
            }
            else if (change == "source")
            {
                var source = (await fixture.Store.ReadAllAsync<SourceItem>()).Single();
                await fixture.Store.WriteAsync(source with { Files = [new("/changed/physical-copy.mkv", 1000)] });
            }
            else
            {
                var person = (await fixture.Store.ReadAsync<Person>("first"))!;
                await fixture.Store.WriteAsync(change == "privacy" ? person with { ReportEnabled = false } :
                    change == "withdrawal" ? person with { LibraryAccessInvalidatedAt = fixture.Now } : person with { MergedIntoId = "second" });
            }
            release.TrySetResult();
            if (change is "privacy" or "withdrawal" or "identity")
            {
                var result = await queue;
                Assert.AreEqual(1, result.Queued);
                var held = (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single(delivery => delivery.PersonId == "first");
                Assert.AreEqual(DeliveryStatus.ReviewRequired, held.Status);
                Assert.AreEqual(0, held.SmtpAttemptCount);
                Assert.IsNull(held.SmtpClaimId);
                Assert.IsNull(held.PublicNoticeGrantId);
                Assert.AreEqual("", held.NoticeContentCiphertext);
                Assert.AreEqual(2, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Length);
                Assert.IsTrue((await fixture.Store.ReadAllAsync<PublicNoticeGrant>()).All(grant => grant.PersonId == "second"));
                Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<PublicNoticeGrant>()).Length);
                Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<PublicNoticeItem>()).Length);
                Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "reports.queued"));
            }
            else
            {
                var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => queue);
                Assert.AreEqual(409, error.StatusCode);
                Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Length);
                Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<PublicNoticeGrant>()).Length);
                Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<PublicNoticeItem>()).Length);
                Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "reports.queued"));
            }
            Assert.AreEqual(0, fixture.Sender.Calls);
        }
        finally
        {
            release.TrySetResult();
        }
    }

    [TestMethod]
    public async Task RepeatedKnownQueuedPreparationDoesNotRenderOrReplaceAnyEnvelopeOrCapability()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1);
        await fixture.Reports.QueueAsync(batch.Id, "administrator", default);
        var deliveries = JsonSerializer.Serialize(await fixture.Store.ReadAllAsync<ReportDelivery>(), ModelJson.Options);
        var grants = JsonSerializer.Serialize(await fixture.Store.ReadAllAsync<PublicNoticeGrant>(), ModelJson.Options);
        await using var process = new NoticeQueueProcess(fixture, new FakeReportRenderer
        {
            BeforeRender = () => throw new AssertFailedException("Already prepared mail must never be rendered again.")
        });
        var result = await process.Reports.QueueAsync(batch.Id, "administrator", default);
        Assert.AreEqual(0, result.Queued);
        Assert.AreEqual(2, result.AlreadyPrepared);
        Assert.IsTrue(deliveries == JsonSerializer.Serialize(await fixture.Store.ReadAllAsync<ReportDelivery>(), ModelJson.Options));
        Assert.IsTrue(grants == JsonSerializer.Serialize(await fixture.Store.ReadAllAsync<PublicNoticeGrant>(), ModelJson.Options));
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "reports.queued"));
    }

    [DataTestMethod]
    [DataRow("queued")]
    [DataRow("accepted")]
    [DataRow("uncertain")]
    public async Task TwoMissingPreparationsCannotReplaceTheOtherWritersCommittedOrCompletedEnvelope(string outcome)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1, secondRecipient: false);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var process = new NoticeQueueProcess(fixture, new FakeReportRenderer
        {
            BeforeRender = () =>
            {
                entered.TrySetResult();
                return release.Task;
            }
        });
        var stale = process.Reports.QueueAsync(batch.Id, "second", default);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await fixture.Reports.QueueAsync(batch.Id, "first", default);
            if (outcome != "queued")
            {
                if (outcome == "uncertain")
                {
                    fixture.Sender.Send = _ => throw new IOException("Synthetic disconnect after possible acceptance.");
                }
                await fixture.Reports.SendQueuedAsync(default);
            }
            var current = (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single();
            Assert.AreEqual(outcome, current.Status.ToString().ToLowerInvariant());
            var before = ModelJson.Change(current).Json;
            var grants = JsonSerializer.Serialize(await fixture.Store.ReadAllAsync<PublicNoticeGrant>(), ModelJson.Options);
            release.TrySetResult();
            var failure = await Assert.ThrowsExceptionAsync<ReportingException>(() => stale);
            Assert.AreEqual(409, failure.StatusCode);
            Assert.IsTrue(before == ModelJson.Change((await fixture.Store.ReadAsync<ReportDelivery>(current.Id))!).Json);
            Assert.IsTrue(grants == JsonSerializer.Serialize(await fixture.Store.ReadAllAsync<PublicNoticeGrant>(), ModelJson.Options));
            Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Length);
            Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "reports.queued"));
        }
        finally
        {
            release.TrySetResult();
        }
    }

    [TestMethod]
    public async Task PermissionFreshnessCrossingCommitRollsBackPreparedCapabilitiesIndexesAndQueueAudit()
    {
        var clock = new RetryCommitTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1, secondRecipient: false);
        var person = (await fixture.Store.ReadAsync<Person>("first"))!;
        var expiry = clock.Now.AddHours(1);
        await fixture.Store.WriteAsync(person with { LibraryGrants = [new("plex:movies", expiry)] });
        var capture = await fixture.Queries.CaptureNoticeQueueAsync(batch.Id);
        await fixture.Reports.QueueAsync(batch.Id, "administrator", default);
        var deliveries = await fixture.Store.ReadAllAsync<ReportDelivery>();
        var grants = await fixture.Store.ReadAllAsync<PublicNoticeGrant>();
        var items = await fixture.Store.ReadAllAsync<PublicNoticeItem>();
        var audits = (await fixture.Store.ReadAllAsync<AuditEntry>()).Where(entry => entry.Action == "reports.queued").ToArray();
        var changes = deliveries.Select(ModelJson.Change).Concat(grants.Select(ModelJson.Change)).Concat(items.Select(ModelJson.Change)).Concat(audits.Select(ModelJson.Change)).ToArray();
        await fixture.Store.CommitAsync(changes.Select(change => change with { Json = null }));
        clock.ExpireOnSecondRead(expiry);
        var writer = new SqliteNoticeOutbox(fixture.DatabasePath, clock);
        var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => writer.QueuePreparedAsync(capture.Batch, capture.Settings, capture.Deliveries, changes, default));
        Assert.AreEqual(409, error.StatusCode);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Length);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<PublicNoticeGrant>()).Length);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<PublicNoticeItem>()).Length);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "reports.queued"));
        var token = PublicNoticeTestPlan.Token(fixture, deliveries.Single());
        Assert.IsNull(await fixture.PublicNotices.AccessAsync(token, default));
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

}
