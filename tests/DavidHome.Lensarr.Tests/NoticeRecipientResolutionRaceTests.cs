using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class NoticeRecipientResolutionRaceTests
{
    [TestMethod]
    public async Task CompetingIndependentApprovalAndNoSendWritersCommitOnlyOneExplicitDecision()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1);
        var person = (await fixture.Store.ReadAsync<Person>("first"))!;
        await fixture.Store.WriteAsync(person with { LibraryAccessInvalidatedAt = clock.Now });
        clock.Now = clock.Now.AddSeconds(1);
        var approval = new SqliteNoticeRecipientResolutions(fixture.DatabasePath, clock);
        var exclusion = new SqliteNoticeRecipientResolutions(fixture.DatabasePath, clock);
        var review = await approval.ReviewAsync(batch.Id, "first", default);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<bool> AttemptAsync(Func<Task<NoticeRecipientStatus>> action)
        {
            await start.Task;
            try
            {
                await action();
                return true;
            }
            catch (ReportingException exception)
            {
                Assert.AreEqual(409, exception.StatusCode);
                return false;
            }
        }
        var first = Task.Run(() => AttemptAsync(() => approval.ApproveAsync(batch.Id, "first", review.Revision, review.Fingerprint, "admin-a", default)));
        var second = Task.Run(() => AttemptAsync(() => exclusion.ExcludeAsync(batch.Id, "first", review.Revision, review.Fingerprint, "Explicit competing No Send decision", "admin-b", default)));
        start.TrySetResult();
        var results = await Task.WhenAll(first, second);
        Assert.AreEqual(1, results.Count(result => result));
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<NoticeRecipientAcknowledgement>()).Length + (await fixture.Store.ReadAllAsync<CleanupBatch>()).Single().NoticeExclusions.Length);
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action is "notice.recipient.current-facts-approved" or "notice.recipient.not-notified"));
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<PublicNoticeGrant>()).Length);
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

    [TestMethod]
    public async Task CanonicalApprovalCannotBeReplacedOrDeletedAfterExplicitConfirmation()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1);
        var person = (await fixture.Store.ReadAsync<Person>("first"))!;
        await fixture.Store.WriteAsync(person with { LibraryAccessInvalidatedAt = clock.Now });
        clock.Now = clock.Now.AddSeconds(1);
        var writer = new SqliteNoticeRecipientResolutions(fixture.DatabasePath, clock);
        var review = await writer.ReviewAsync(batch.Id, "first", default);
        await writer.ApproveAsync(batch.Id, "first", review.Revision, review.Fingerprint, "admin", default);
        var approval = (await fixture.Store.ReadAllAsync<NoticeRecipientAcknowledgement>()).Single();
        await Assert.ThrowsExceptionAsync<SqliteException>(() => fixture.Store.WriteAsync(approval with { Actor = "replacement", PrivacyEpoch = clock.Now.AddSeconds(1) }));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Store.DeleteAsync<NoticeRecipientAcknowledgement>(approval.Id));
        Assert.AreEqual(ModelJson.Change(approval).Json, ModelJson.Change((await fixture.Store.ReadAsync<NoticeRecipientAcknowledgement>(approval.Id))!).Json);
    }

    [DataTestMethod]
    [DataRow("queued")]
    [DataRow("sending")]
    [DataRow("cap")]
    [DataRow("revision")]
    [DataRow("privacy")]
    [DataRow("cancel")]
    public async Task AbsentHeldRowReviewCannotOverwriteNewOutboxOrAuthorityOrUseStalePlanFacts(string change)
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1);
        var person = (await fixture.Store.ReadAsync<Person>("first"))!;
        await fixture.Store.WriteAsync(person with { LibraryAccessInvalidatedAt = clock.Now });
        clock.Now = clock.Now.AddSeconds(1);
        var firstProcess = new SqliteNoticeRecipientResolutions(fixture.DatabasePath, clock);
        var otherProcess = new SqliteNoticeRecipientResolutions(fixture.DatabasePath, clock);
        var review = await firstProcess.ReviewAsync(batch.Id, "first", default);
        Assert.IsTrue(review.CanApprove, review.Blocker);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Length);
        switch (change)
        {
            case "queued":
            case "sending":
                await fixture.Store.WriteAsync(new ReportDelivery
                {
                    Id = Identity.For(batch.Id, batch.Revision.ToString(), "first"),
                    BatchId = batch.Id,
                    BatchRevision = batch.Revision,
                    PersonId = "first",
                    Status = Enum.Parse<DeliveryStatus>(change, true),
                    SmtpAttemptCount = change == "sending" ? 1 : 0,
                    SmtpClaimId = change == "sending" ? "other-process-claim" : null,
                    NoticeContentCiphertext = "other-process-immutable-envelope"
                });
                break;
            case "cap":
                await fixture.Store.WriteAsync(new PublicNoticeGrant
                {
                    Id = new string('c', 64),
                    BatchId = batch.Id,
                    Revision = batch.Revision,
                    PersonId = "first",
                    NoticesStartedAt = batch.NoticesStartedAt!.Value,
                    NoticeDays = batch.NoticeDays
                });
                break;
            case "revision":
                await fixture.Store.WriteAsync(batch with { Revision = batch.Revision + 1 });
                break;
            case "privacy":
                await fixture.Store.WriteAsync(person with { ReportEnabled = false, LibraryAccessInvalidatedAt = clock.Now });
                break;
            case "cancel":
                await fixture.Store.WriteAsync(new CleanupCancellation { Id = batch.Id, Revision = batch.Revision, RequestedAt = clock.Now });
                break;
        }
        var rows = (await fixture.Store.ReadAllAsync<ReportDelivery>()).Select(ModelJson.Change).ToArray();
        var grants = (await fixture.Store.ReadAllAsync<PublicNoticeGrant>()).Select(ModelJson.Change).ToArray();
        var currentBatch = ModelJson.Change((await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!).Json;
        var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => otherProcess.ApproveAsync(batch.Id, "first", review.Revision, review.Fingerprint, "admin", default));
        Assert.AreEqual(409, error.StatusCode);
        var excluded = await Assert.ThrowsExceptionAsync<ReportingException>(() => otherProcess.ExcludeAsync(batch.Id, "first", review.Revision, review.Fingerprint, "Explicit No Send cannot erase another writer", "admin", default));
        Assert.AreEqual(409, excluded.StatusCode);
        CollectionAssert.AreEqual(rows, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Select(ModelJson.Change).ToArray());
        CollectionAssert.AreEqual(grants, (await fixture.Store.ReadAllAsync<PublicNoticeGrant>()).Select(ModelJson.Change).ToArray());
        Assert.AreEqual(currentBatch, ModelJson.Change((await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!).Json);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<NoticeRecipientAcknowledgement>()).Length);
        Assert.IsFalse((await fixture.Store.ReadAllAsync<AuditEntry>()).Any(entry => entry.Action is "notice.recipient.current-facts-approved" or "notice.recipient.not-notified"));
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task FailedResolutionAuditRollsBackAcknowledgementOrExcludedLedgerAndOutbox(bool noSend)
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1);
        var person = (await fixture.Store.ReadAsync<Person>("first"))!;
        await fixture.Store.WriteAsync(person with { LibraryAccessInvalidatedAt = clock.Now });
        clock.Now = clock.Now.AddSeconds(1);
        var writer = new SqliteNoticeRecipientResolutions(fixture.DatabasePath, clock);
        var review = await writer.ReviewAsync(batch.Id, "first", default);
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "CREATE TRIGGER reject_recipient_resolution BEFORE INSERT ON documents WHEN new.type='AuditEntry' AND json_extract(new.json,'$.action') IN ('notice.recipient.current-facts-approved','notice.recipient.not-notified') BEGIN SELECT RAISE(ABORT,'synthetic resolution audit rollback'); END";
        await command.ExecuteNonQueryAsync();
        await Assert.ThrowsExceptionAsync<SqliteException>(() => noSend
            ? writer.ExcludeAsync(batch.Id, "first", review.Revision, review.Fingerprint, "Synthetic explicit no notification", "admin", default)
            : writer.ApproveAsync(batch.Id, "first", review.Revision, review.Fingerprint, "admin", default));
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Length);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<NoticeRecipientAcknowledgement>()).Length);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<PublicNoticeGrant>()).Length);
        Assert.AreEqual(0, (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.NoticeExclusions.Length);
        Assert.IsNull((await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.DeleteAfter);
    }

    [TestMethod]
    public async Task EligibleOrArbitraryRecipientCannotUseResolutionAndNullNoSendReasonNeverBecomesApproval()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1);
        var writer = new SqliteNoticeRecipientResolutions(fixture.DatabasePath, clock);
        var eligible = await writer.ReviewAsync(batch.Id, "first", default);
        Assert.IsFalse(eligible.CanApprove);
        Assert.IsFalse(eligible.CanExclude);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => writer.ApproveAsync(batch.Id, "first", eligible.Revision, eligible.Fingerprint, "admin", default));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => writer.ExcludeAsync(batch.Id, "first", eligible.Revision, eligible.Fingerprint, "Cannot skip an arbitrary eligible contact", "admin", default));
        var missing = await Assert.ThrowsExceptionAsync<ReportingException>(() => writer.ReviewAsync(batch.Id, "not-captured", default));
        Assert.AreEqual(404, missing.StatusCode);
        var person = (await fixture.Store.ReadAsync<Person>("first"))!;
        await fixture.Store.WriteAsync(person with { LibraryAccessInvalidatedAt = clock.Now });
        clock.Now = clock.Now.AddSeconds(1);
        var held = await writer.ReviewAsync(batch.Id, "first", default);
        Assert.IsTrue(held.CanApprove);
        var required = await Assert.ThrowsExceptionAsync<ReportingException>(() => writer.ExcludeAsync(batch.Id, "first", held.Revision, held.Fingerprint, null!, "admin", default));
        Assert.AreEqual(400, required.StatusCode);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<NoticeRecipientAcknowledgement>()).Length);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Length);
        Assert.AreEqual(0, (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.NoticeExclusions.Length);
    }
}
