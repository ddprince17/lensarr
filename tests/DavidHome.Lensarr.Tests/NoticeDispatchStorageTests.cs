using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class NoticeDispatchStorageTests
{
    [TestMethod]
    public async Task RecoveryPreservesActiveClaimAndExpiredSendingNeverAcceptsALateOutcomeOrBecomesDue()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1, secondRecipient: false);
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        var expected = (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single();
        var lease = new SmtpDispatchLease(fixture.Store, clock, new());
        var owner = (await lease.TryAcquireAsync(default))!;
        var outbox = new SqliteNoticeOutbox(fixture.DatabasePath);
        var claimed = (await outbox.TryClaimAsync(expected, owner, clock.Now, 5, default))!;
        Assert.AreEqual(0, await outbox.RecoverExpiredAsync(clock.Now, default));
        Assert.AreEqual(DeliveryStatus.Sending, (await fixture.Store.ReadAsync<ReportDelivery>(claimed.Id))!.Status);
        clock.Now += SmtpDispatchLease.Duration;
        Assert.AreEqual(1, await outbox.RecoverExpiredAsync(clock.Now, default));
        Assert.AreEqual(0, await outbox.RecoverExpiredAsync(clock.Now, default));
        Assert.IsFalse(await outbox.CompleteClaimAsync(claimed with { Status = DeliveryStatus.Accepted }, owner, clock.Now, default));
        Assert.AreEqual(0, (await outbox.DueAsync(clock.Now, 100, default)).Length);
        var uncertain = (await fixture.Store.ReadAsync<ReportDelivery>(claimed.Id))!;
        Assert.AreEqual(DeliveryStatus.Uncertain, uncertain.Status);
        Assert.AreEqual(1, uncertain.SmtpAttemptCount);
        Assert.AreEqual(expected.NoticeContentCiphertext, uncertain.NoticeContentCiphertext);
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "notice.smtp.interrupted"));
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

    [TestMethod]
    public async Task OutcomeCommitWhitelistsMetadataAndCannotReplaceFrozenRecipientMailOrAnExistingOutcome()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1, secondRecipient: false);
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        var expected = (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single();
        var owner = (await new SmtpDispatchLease(fixture.Store, fixture.Clock, new()).TryAcquireAsync(default))!;
        var outbox = new SqliteNoticeOutbox(fixture.DatabasePath);
        var claim = (await outbox.TryClaimAsync(expected, owner, fixture.Clock.GetUtcNow(), 5, default))!;
        var outcome = claim with { Status = DeliveryStatus.Accepted, BatchId = "different", PersonId = "different", Recipient = "different@example.test", NoticeContentCiphertext = "replacement" };
        Assert.IsTrue(await outbox.CompleteClaimAsync(outcome, owner, fixture.Clock.GetUtcNow(), default));
        Assert.IsFalse(await outbox.CompleteClaimAsync(claim with { Status = DeliveryStatus.Failed }, owner, fixture.Clock.GetUtcNow(), default));
        var accepted = (await fixture.Store.ReadAsync<ReportDelivery>(claim.Id))!;
        Assert.AreEqual(DeliveryStatus.Accepted, accepted.Status);
        Assert.AreEqual(expected.BatchId, accepted.BatchId);
        Assert.AreEqual(expected.PersonId, accepted.PersonId);
        Assert.AreEqual(expected.Recipient, accepted.Recipient);
        Assert.AreEqual(expected.NoticeContentCiphertext, accepted.NoticeContentCiphertext);
        Assert.AreEqual(expected.PublicNoticeGrantId, accepted.PublicNoticeGrantId);
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "notice.smtp.accepted"));
    }

    [TestMethod]
    public async Task StalePreflightFailureCannotOverwriteAnAlreadyClaimedSend()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1, secondRecipient: false);
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        var expected = (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single();
        var owner = (await new SmtpDispatchLease(fixture.Store, fixture.Clock, new()).TryAcquireAsync(default))!;
        var outbox = new SqliteNoticeOutbox(fixture.DatabasePath);
        Assert.IsNotNull(await outbox.TryClaimAsync(expected, owner, fixture.Clock.GetUtcNow(), 5, default));
        Assert.IsFalse(await outbox.UpdateUnclaimedAsync(expected, expected with { Status = DeliveryStatus.Failed, Error = "Stale preflight" }, owner, fixture.Clock.GetUtcNow(), default));
        Assert.AreEqual(DeliveryStatus.Sending, (await fixture.Store.ReadAsync<ReportDelivery>(expected.Id))!.Status);
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

    [TestMethod]
    public async Task TwoIndependentClaimTransactionsPersistExactlyOneAttemptAndAudit()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1, secondRecipient: false);
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        var expected = (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single();
        var owner = (await new SmtpDispatchLease(fixture.Store, fixture.Clock, new()).TryAcquireAsync(default))!;
        var first = new SqliteNoticeOutbox(fixture.DatabasePath);
        var second = new SqliteNoticeOutbox(fixture.DatabasePath);
        var claims = await Task.WhenAll(first.TryClaimAsync(expected, owner, fixture.Clock.GetUtcNow(), 5, default),
            second.TryClaimAsync(expected, owner, fixture.Clock.GetUtcNow(), 5, default));
        Assert.AreEqual(1, claims.Count(value => value is not null));
        var persisted = (await fixture.Store.ReadAsync<ReportDelivery>(expected.Id))!;
        Assert.AreEqual(DeliveryStatus.Sending, persisted.Status);
        Assert.AreEqual(1, persisted.SmtpAttemptCount);
        Assert.AreEqual(expected.NoticeContentCiphertext, persisted.NoticeContentCiphertext);
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "notice.smtp.claimed"));
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

    [DataTestMethod]
    [DataRow("privacy")]
    [DataRow("cancel")]
    [DataRow("revision")]
    [DataRow("mail")]
    [DataRow("unknown-attempt")]
    public async Task ChangedCanonicalClaimPrerequisitesNeverRecordAnAttempt(string change)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1, secondRecipient: false);
        await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        var expected = (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single();
        var owner = (await new SmtpDispatchLease(fixture.Store, fixture.Clock, new()).TryAcquireAsync(default))!;
        if (change == "privacy")
        {
            var person = (await fixture.Store.ReadAsync<Person>(expected.PersonId))!;
            await fixture.Store.WriteAsync(person with { ReportEnabled = false });
        }
        else if (change == "cancel")
        {
            await fixture.Workflow.CancelAsync(batch.Id, "admin", default);
        }
        else if (change == "revision")
        {
            await fixture.Store.WriteAsync(batch with { Revision = batch.Revision + 1 });
        }
        else if (change == "mail")
        {
            await fixture.Store.WriteAsync(expected with { Subject = "Changed after due query" });
        }
        else
        {
            expected = expected with { SmtpAttemptCount = null };
            await fixture.Store.WriteAsync(expected);
        }
        var claim = await new SqliteNoticeOutbox(fixture.DatabasePath).TryClaimAsync(expected, owner, fixture.Clock.GetUtcNow(), 5, default);
        Assert.IsNull(claim);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "notice.smtp.claimed"));
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

    [TestMethod]
    public async Task IndependentStoreInstancesShareOnlyOneSmtpLeaseAndCannotReleaseAnotherOwnersClaim()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        await fixture.InitializeAsync();
        using var otherStore = new SqliteReportingStore(fixture.DatabasePath);
        var first = new SmtpDispatchLease(fixture.Store, clock, new());
        var second = new SmtpDispatchLease(otherStore, clock, new());
        var claims = await Task.WhenAll(first.TryAcquireAsync(default), second.TryAcquireAsync(default));
        Assert.AreEqual(1, claims.Count(value => value is not null));
        var owner = claims.Single(value => value is not null)!;
        await second.ReleaseAsync("another-claim", null, default);
        Assert.IsNull(await first.TryAcquireAsync(default));
        Assert.IsTrue(await first.RenewAsync(owner, default));
        await first.ReleaseAsync(owner, null, default);
        Assert.IsNull(await second.TryAcquireAsync(default));
        clock.Now += TimeSpan.FromSeconds(2);
        Assert.IsNotNull(await second.TryAcquireAsync(default));
    }

    [TestMethod]
    public async Task ExpiredOwnerCannotRenewOrReleaseReplacementAndSendingNeverBecomesDue()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        await fixture.InitializeAsync();
        var lease = new SmtpDispatchLease(fixture.Store, clock, new());
        var original = (await lease.TryAcquireAsync(default))!;
        await fixture.Store.WriteAsync(new ReportDelivery { Id = "claimed", Status = DeliveryStatus.Sending, SmtpClaimId = original, SmtpAttemptCount = 1 });
        clock.Now += SmtpDispatchLease.Duration;
        var replacement = await lease.TryAcquireAsync(default);
        Assert.IsNotNull(replacement);
        Assert.IsFalse(await lease.RenewAsync(original, default));
        await lease.ReleaseAsync(original, null, default);
        Assert.AreEqual(replacement, (await fixture.Store.ReadAsync<SmtpDispatchState>(SmtpDispatchLease.StateId))!.Owner);
        var due = await new SqliteNoticeOutbox(fixture.DatabasePath).DueAsync(clock.Now, 100, default);
        Assert.AreEqual(0, due.Length);
        Assert.AreEqual(DeliveryStatus.Sending, (await fixture.Store.ReadAsync<ReportDelivery>("claimed"))!.Status);
    }

    [TestMethod]
    public async Task DueQueryIsBoundedOrdersAcrossOffsetsAndExcludesTerminalOrClaimedDeliveries()
    {
        var now = DateTimeOffset.UtcNow;
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteManyAsync(Enumerable.Range(0, 130).Select(index => new ReportDelivery
        {
            Id = index.ToString("D3"),
            Status = DeliveryStatus.Queued,
            NextAttemptAt = now.AddSeconds(-index).ToOffset(TimeSpan.FromHours(5))
        }));
        foreach (var status in new[] { DeliveryStatus.Accepted, DeliveryStatus.Sending, DeliveryStatus.Uncertain, DeliveryStatus.Excluded, DeliveryStatus.Failed })
        {
            await fixture.Store.WriteAsync(new ReportDelivery { Id = status.ToString(), Status = status });
        }
        await fixture.Store.WriteAsync(new ReportDelivery { Id = "later", Status = DeliveryStatus.Deferred, NextAttemptAt = now.AddMinutes(1) });
        var query = new SqliteNoticeOutbox(fixture.DatabasePath);
        var due = await query.DueAsync(now, 100, default);
        Assert.AreEqual(100, due.Length);
        Assert.AreEqual("129", due[0].Id);
        Assert.IsTrue(due.All(delivery => delivery.Status == DeliveryStatus.Queued));
        await Assert.ThrowsExceptionAsync<ArgumentOutOfRangeException>(() => query.DueAsync(now, 101, default));
    }
}
