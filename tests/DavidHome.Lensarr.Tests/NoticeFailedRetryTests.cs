using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class NoticeFailedRetryTests
{
    [TestMethod]
    public async Task ExplicitFailedRetryStartsANewBoundedCycleWithoutResettingLifetimeClaimsOrBypassingGlobalCooldown()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        var (batch, original) = await PrepareAsync(fixture);
        var waiting = batch with { Status = BatchStatus.Waiting, NoticesCompletedAt = clock.Now, DeleteAfter = clock.Now.AddDays(batch.NoticeDays) };
        await fixture.Store.WriteAsync(waiting);
        var exhausted = original with { SmtpAttemptCount = 5, SmtpCycleStartAttemptCount = 0, SmtpClaimId = "prior-known-negative-claim" };
        await fixture.Store.WriteAsync(exhausted);
        var cooldown = new SmtpDispatchState { Id = SmtpDispatchLease.StateId, NextStartAt = clock.Now.AddSeconds(10) };
        await fixture.Store.WriteAsync(cooldown);
        await fixture.Reports.RetryAsync(exhausted.Id, "administrator", default);
        var queued = (await fixture.Store.ReadAsync<ReportDelivery>(exhausted.Id))!;
        Assert.AreEqual(5, queued.SmtpAttemptCount);
        Assert.AreEqual(5, queued.SmtpCycleStartAttemptCount);
        Assert.AreEqual(exhausted.SmtpClaimId, queued.SmtpClaimId);
        Assert.AreEqual(exhausted.NoticeContentCiphertext, queued.NoticeContentCiphertext);
        await fixture.Reports.SendQueuedAsync(default);
        Assert.AreEqual(0, fixture.Sender.Calls);
        Assert.AreEqual(cooldown.NextStartAt, (await fixture.Store.ReadAsync<SmtpDispatchState>(SmtpDispatchLease.StateId))!.NextStartAt);
        clock.Now += TimeSpan.FromSeconds(11);
        fixture.Sender.Send = _ => Task.FromException(new SmtpSubmissionException("Synthetic known temporary rejection", true, 451));
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            await fixture.Reports.SendQueuedAsync(default);
            var current = (await fixture.Store.ReadAsync<ReportDelivery>(exhausted.Id))!;
            Assert.AreEqual(5 + attempt, current.SmtpAttemptCount);
            Assert.AreEqual(attempt, NoticeRetryPolicy.CycleAttemptCount(current));
            Assert.AreEqual(exhausted.NoticeContentCiphertext, current.NoticeContentCiphertext);
            Assert.AreEqual(exhausted.PublicNoticeGrantId, current.PublicNoticeGrantId);
            if (attempt < 5)
            {
                Assert.AreEqual(DeliveryStatus.Deferred, current.Status);
                clock.Now = current.NextAttemptAt!.Value.AddTicks(1);
            }
            else
            {
                Assert.AreEqual(DeliveryStatus.Failed, current.Status);
            }
        }
        clock.Now += TimeSpan.FromHours(2);
        await fixture.Reports.SendQueuedAsync(default);
        Assert.AreEqual(5, fixture.Sender.Calls);
        var page = await new SqliteNoticeDeliveryQueries(fixture.DatabasePath).ReadAsync(batch.Id, new(), 5, clock.Now, default);
        Assert.IsTrue(page.Items.Single().CanRetry);
        Assert.AreEqual(10, page.Items[0].SmtpAttemptCount);
        Assert.AreEqual(5, page.Items[0].AutomaticAttemptCount);
        await fixture.Reports.RetryAsync(exhausted.Id, "administrator", default);
        var next = (await fixture.Store.ReadAsync<ReportDelivery>(exhausted.Id))!;
        Assert.AreEqual(10, next.SmtpAttemptCount);
        Assert.AreEqual(10, next.SmtpCycleStartAttemptCount);
        Assert.AreEqual(waiting.DeleteAfter, (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.DeleteAfter);
        Assert.AreEqual(2, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "notice.failed-retry.queued"));
    }

    [TestMethod]
    public async Task FailedOnlyRetryDuringWaitingPreservesOriginalEnvelopeCapabilitiesAttemptsAndDeadline()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        var (batch, delivery) = await PrepareAsync(fixture);
        var waiting = batch with { Status = BatchStatus.Waiting, NoticesCompletedAt = clock.Now, DeleteAfter = clock.Now.AddDays(batch.NoticeDays) };
        await fixture.Store.WriteAsync(waiting);
        var before = ModelJson.Change(waiting).Json;
        var grants = (await fixture.Store.ReadAllAsync<PublicNoticeGrant>()).Select(grant => ModelJson.Change(grant).Json).ToArray();
        var items = (await fixture.Store.ReadAllAsync<PublicNoticeItem>()).Select(item => ModelJson.Change(item).Json).ToArray();
        clock.Now += TimeSpan.FromHours(1);
        await fixture.Reports.RetryAsync(delivery.Id, "administrator", default);
        var queued = (await fixture.Store.ReadAsync<ReportDelivery>(delivery.Id))!;
        Assert.AreEqual(DeliveryStatus.Queued, queued.Status);
        Assert.AreEqual(1, queued.SmtpAttemptCount);
        Assert.AreEqual(delivery.SmtpAttemptedAt, queued.SmtpAttemptedAt);
        Assert.AreEqual(delivery.NoticeContentCiphertext, queued.NoticeContentCiphertext);
        Assert.AreEqual(delivery.PublicNoticeGrantId, queued.PublicNoticeGrantId);
        Assert.AreEqual(delivery.Subject, queued.Subject);
        Assert.AreEqual(0, fixture.Sender.Calls);
        await fixture.Reports.SendQueuedAsync(default);
        Assert.AreEqual(1, fixture.Sender.Calls);
        Assert.AreEqual(DeliveryStatus.Accepted, (await fixture.Store.ReadAsync<ReportDelivery>(delivery.Id))!.Status);
        Assert.AreEqual(before, ModelJson.Change((await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!).Json);
        CollectionAssert.AreEqual(grants, (await fixture.Store.ReadAllAsync<PublicNoticeGrant>()).Select(grant => ModelJson.Change(grant).Json).ToArray());
        CollectionAssert.AreEqual(items, (await fixture.Store.ReadAllAsync<PublicNoticeItem>()).Select(item => ModelJson.Change(item).Json).ToArray());
        Assert.AreEqual(delivery.NoticeContentCiphertext, fixture.Sender.Delivery!.NoticeContentCiphertext);
    }

    [DataTestMethod]
    [DataRow(DeliveryStatus.Uncertain)]
    [DataRow(DeliveryStatus.Accepted)]
    [DataRow(DeliveryStatus.Excluded)]
    [DataRow(DeliveryStatus.Queued)]
    [DataRow(DeliveryStatus.Sending)]
    [DataRow(DeliveryStatus.Deferred)]
    [DataRow(DeliveryStatus.Paused)]
    public async Task RetryNeverReclassifiesAStateOtherThanFailed(DeliveryStatus status)
    {
        await using var fixture = new TestFixture();
        var (_, failed) = await PrepareAsync(fixture);
        var original = failed with { Status = status };
        await fixture.Store.WriteAsync(original);
        var before = ModelJson.Change(original).Json;
        var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Reports.RetryAsync(original.Id, "administrator", default));
        Assert.AreEqual(409, error.StatusCode);
        Assert.AreEqual(before, ModelJson.Change((await fixture.Store.ReadAsync<ReportDelivery>(original.Id))!).Json);
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

    [DataTestMethod]
    [DataRow("unknownAttempts")]
    [DataRow("unknownOutcome")]
    [DataRow("acceptedEvidence")]
    [DataRow("deadline")]
    [DataRow("privacy")]
    [DataRow("stale")]
    [DataRow("cancel")]
    public async Task AFailedLabelDoesNotOverrideHistoricalEvidenceOrCurrentAuthority(string reason)
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        var (batch, delivery) = await PrepareAsync(fixture);
        if (reason == "unknownAttempts")
        {
            delivery = delivery with { SmtpAttemptCount = null };
        }
        else if (reason == "unknownOutcome")
        {
            delivery = delivery with { SmtpFailureReason = null };
        }
        else if (reason == "acceptedEvidence")
        {
            delivery = delivery with { SentAt = clock.Now };
        }
        else if (reason == "deadline")
        {
            await fixture.Store.WriteAsync(batch with { Status = BatchStatus.Waiting, NoticesCompletedAt = clock.Now.AddDays(-batch.NoticeDays), DeleteAfter = clock.Now });
        }
        else if (reason is "privacy" or "stale")
        {
            var person = (await fixture.Store.ReadAsync<Person>(delivery.PersonId))!;
            await fixture.Store.WriteAsync(reason == "privacy" ? person with { ReportEnabled = false } : person with { LibraryGrants = [new("plex:movies", clock.Now.AddSeconds(-1))] });
        }
        else
        {
            await fixture.Workflow.CancelAsync(batch.Id, "administrator", default);
        }
        await fixture.Store.WriteAsync(delivery);
        var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Reports.RetryAsync(delivery.Id, "administrator", default));
        Assert.AreEqual(409, error.StatusCode);
        Assert.AreEqual(ModelJson.Change(delivery).Json, ModelJson.Change((await fixture.Store.ReadAsync<ReportDelivery>(delivery.Id))!).Json);
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

    [TestMethod]
    public async Task DeadlineCrossingBeforeCommitRollsBackQueuedStateAndAudit()
    {
        var clock = new RetryCommitTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        var (batch, delivery) = await PrepareAsync(fixture);
        var waiting = batch with { Status = BatchStatus.Waiting, NoticesCompletedAt = clock.Now, DeleteAfter = clock.Now.AddDays(batch.NoticeDays) };
        await fixture.Store.WriteAsync(waiting);
        clock.ExpireOnSecondRead(waiting.DeleteAfter!.Value);
        var outbox = new SqliteNoticeOutbox(fixture.DatabasePath, clock);
        var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => outbox.RetryFailedAsync([delivery], waiting, "administrator", default));
        Assert.AreEqual(409, error.StatusCode);
        Assert.AreEqual(ModelJson.Change(delivery).Json, ModelJson.Change((await fixture.Store.ReadAsync<ReportDelivery>(delivery.Id))!).Json);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "notice.failed-retry.queued"));
    }

    [TestMethod]
    public async Task AtomicRetryAuditFailureDoesNotLoseOriginalFailedEnvelope()
    {
        await using var fixture = new TestFixture();
        var (_, delivery) = await PrepareAsync(fixture);
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "CREATE TRIGGER fail_retry_audit BEFORE INSERT ON documents WHEN NEW.type='AuditEntry' AND json_extract(NEW.json,'$.action')='notice.failed-retry.queued' BEGIN SELECT RAISE(ABORT,'Synthetic audit rollback'); END";
        await command.ExecuteNonQueryAsync();
        await Assert.ThrowsExceptionAsync<SqliteException>(() => fixture.Reports.RetryAsync(delivery.Id, "administrator", default));
        Assert.AreEqual(ModelJson.Change(delivery).Json, ModelJson.Change((await fixture.Store.ReadAsync<ReportDelivery>(delivery.Id))!).Json);
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

    private static async Task<(CleanupBatch Batch, ReportDelivery Delivery)> PrepareAsync(TestFixture fixture)
    {
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 3, secondRecipient: false);
        await fixture.Reports.QueueAsync(batch.Id, "administrator", default);
        var delivery = (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single() with
        {
            Status = DeliveryStatus.Failed,
            SmtpAttemptCount = 1,
            SmtpAttemptedAt = fixture.Clock.GetUtcNow(),
            SmtpStatusCode = 550,
            SmtpFailureReason = SmtpFailureReason.Message
        };
        await fixture.Store.WriteAsync(delivery);
        return (batch, delivery);
    }
}
