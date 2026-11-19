using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class NoticePartialQueueTests
{
    [TestMethod]
    public async Task FreshCurrentAccessForSameCanonicalRecipientQueuesWithoutAdministratorApproval()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 2);
        var person = (await fixture.Store.ReadAsync<Person>("first"))!;
        await fixture.Store.WriteAsync(person with { LibraryAccessInvalidatedAt = batch.NoticesStartedAt!.Value.AddTicks(1) });
        person = (await fixture.Store.ReadAsync<Person>("first"))!;
        var requirements = batch.Targets.Select(target => target.LibraryIds).ToArray();
        var currentCapture = CurrentNoticeScopeCaptureBinding.Create(batch, person, requirements, fixture.Clock.GetUtcNow());
        Assert.IsTrue(CurrentNoticeScopeCaptureBinding.Valid(currentCapture, batch, person, requirements, fixture.Clock.GetUtcNow()));

        var result = await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        var queuedRows = await fixture.Store.ReadAllAsync<ReportDelivery>();

        Assert.AreEqual(2, result.Queued);
        Assert.AreEqual(0, result.HeldReview);
        Assert.AreEqual(0, result.HeldBlocked);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<NoticeRecipientAcknowledgement>()).Length);
        var first = queuedRows.Single(row => row.PersonId == "first");
        Assert.AreEqual(DeliveryStatus.Queued, first.Status);
        Assert.IsNull(first.RecipientAcknowledgementId);
        Assert.IsNotNull(first.CurrentNoticeScopeCapture);
        var mail = fixture.NoticeProtection.ReadMail(first.NoticeContentCiphertext);
        Assert.IsNotNull(await fixture.NoticeQueries.PageAsync(NoticeTokens.Hash(mail.Token!)!, "", 0, 10, default));
        Assert.AreEqual(0, fixture.Sender.Calls, "Queueing must not submit mail to SMTP.");

        await fixture.Reports.SendQueuedAsync(default);

        Assert.AreEqual(2, fixture.Sender.Calls);
        Assert.IsTrue((await fixture.Store.ReadAllAsync<ReportDelivery>()).All(delivery => delivery.Status == DeliveryStatus.Accepted));
    }

    [TestMethod]
    public async Task UnsafeFirstSendIsMarkedNotNotifiedWithoutReasonCaptureOrCapability()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1);
        var person = (await fixture.Store.ReadAsync<Person>("first"))!;
        await fixture.Store.WriteAsync(person with { LibraryAccessConfirmed = false, AllowedLibraryIds = [] });

        var result = await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        var excluded = (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single(delivery => delivery.PersonId == "first");

        Assert.AreEqual(1, result.Queued, $"notNotified={result.NotNotified}; heldReview={result.HeldReview}; heldBlocked={result.HeldBlocked}; status={excluded.Status}; reason={excluded.PreparationReason}; exclusion={excluded.ExclusionReason}");
        Assert.AreEqual(1, result.NotNotified, $"heldReview={result.HeldReview}; heldBlocked={result.HeldBlocked}; status={excluded.Status}; reason={excluded.PreparationReason}; exclusion={excluded.ExclusionReason}");
        Assert.AreEqual(0, result.HeldReview);
        Assert.AreEqual(0, result.HeldBlocked);
        Assert.AreEqual(DeliveryStatus.Excluded, excluded.Status);
        Assert.AreEqual(NoticeExclusionReason.CurrentFactsUnavailable, excluded.ExclusionReason);
        Assert.AreEqual(0, excluded.SmtpAttemptCount);
        Assert.IsNull(excluded.PublicNoticeGrantId);
        Assert.IsNull(excluded.RecipientAcknowledgementId);
        Assert.IsNull(excluded.CurrentNoticeScopeCapture);
        Assert.AreEqual("", excluded.NoticeContentCiphertext);
        Assert.AreEqual("", excluded.Html);
        var ledger = (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.NoticeExclusions.Single(entry => entry.PersonId == "first");
        Assert.AreEqual(NoticeExclusionReason.CurrentFactsUnavailable, ledger.Reason);
        Assert.IsNull(ledger.Actor);
        Assert.IsNull(ledger.ReviewReason);
        Assert.IsNotNull(ledger.FrozenSelectionHash);
        Assert.AreEqual(0, fixture.Sender.Calls);

        var auditCount = (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "notice.recipient.not-notified");
        var repeat = await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        Assert.AreEqual(0, repeat.Queued);
        Assert.AreEqual(1, repeat.NotNotified);
        Assert.AreEqual(auditCount, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "notice.recipient.not-notified"));
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

    [TestMethod]
    public async Task LaterPermissionEpochPermanentlyRevokesNewCaptureEvenWhenOldFieldsAreRestored()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1);
        var person = (await fixture.Store.ReadAsync<Person>("first"))!;
        await fixture.Store.WriteAsync(person with { LibraryAccessInvalidatedAt = batch.NoticesStartedAt });
        var queued = await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        Assert.AreEqual(2, queued.Queued);
        var delivery = (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single(row => row.PersonId == "first");
        Assert.IsNotNull(delivery.CurrentNoticeScopeCapture);
        Assert.IsNull(delivery.RecipientAcknowledgementId);

        var invalidated = person with { LibraryAccessInvalidatedAt = clock.GetUtcNow().AddSeconds(1) };
        await fixture.Store.WriteAsync(invalidated);
        await fixture.Store.WriteAsync(person with { LibraryAccessInvalidatedAt = batch.NoticesStartedAt });
        var revocationId = CurrentNoticeScopeCaptureBinding.RevocationId(delivery.CurrentNoticeScopeCapture!);
        Assert.IsNotNull(await fixture.Store.ReadAsync<CurrentNoticeScopeCaptureRevocation>(revocationId));

        await fixture.Reports.SendQueuedAsync(default);

        Assert.AreEqual(1, fixture.Sender.Calls, "Only the independent, unchanged recipient may reach the fake sender.");
        Assert.AreEqual(DeliveryStatus.Failed, (await fixture.Store.ReadAsync<ReportDelivery>(delivery.Id))!.Status);
        Assert.AreEqual(DeliveryStatus.Accepted, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single(row => row.PersonId == "second").Status);
    }

    [TestMethod]
    public async Task QueueResultReportsUnsafeIdentityWithoutCreatingReviewAuthority()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1, recipientCount: 4);
        var first = (await fixture.Store.ReadAsync<Person>("first"))!;
        await fixture.Store.WriteAsync(first with { LibraryAccessInvalidatedAt = batch.NoticesStartedAt!.Value.AddTicks(1) });
        var missingEmail = (await fixture.Store.ReadAsync<Person>("second"))!;
        await fixture.Store.WriteAsync(missingEmail with { Email = null });
        await fixture.Store.WriteAsync(new Person { Id = "recipient-3", Name = "Changed captured identity", MergedIntoId = "first" });

        var before = await fixture.Queries.NoticePreparationAsync(batch.Id, DateTimeOffset.UtcNow);
        Assert.AreEqual(2, before.Summary.Eligible);
        Assert.AreEqual(0, before.Summary.HeldReview);
        Assert.AreEqual(1, before.Summary.HeldBlocked);
        Assert.AreEqual(1, before.Summary.Excludable);

        var queued = await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        Assert.AreEqual(2, queued.Queued);
        Assert.AreEqual(1, queued.ExcludedMissingEmail);
        Assert.AreEqual(1, queued.NotNotified);
        Assert.AreEqual(0, queued.HeldReview);
        Assert.AreEqual(0, queued.HeldBlocked);
        var missingEmailDelivery = (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single(row => row.PersonId == "second");
        Assert.AreEqual(DeliveryStatus.Excluded, missingEmailDelivery.Status,
            $"status={missingEmailDelivery.Status}; reason={missingEmailDelivery.ExclusionReason}; preparation={missingEmailDelivery.PreparationReason}; error={missingEmailDelivery.Error}");
        Assert.AreEqual(NoticeExclusionReason.MissingEmail, missingEmailDelivery.ExclusionReason);

        var after = await fixture.Queries.NoticeRecipientStatusesAsync(batch.Id, new() { PageSize = 10 }, DateTimeOffset.UtcNow);
        Assert.AreEqual(2, after.Summary.NotNotified);
        var blocked = after.Items.Single(row => row.PersonId == "recipient-3");
        Assert.AreEqual("notNotified", blocked.Disposition);
        Assert.AreEqual("identityChanged", blocked.Reason);
        Assert.AreEqual(1, after.Summary.NotNotifiedReasons["identityChanged"]);
        Assert.IsFalse(blocked.RequiresReview);
        Assert.IsFalse(blocked.CanApprove);
        Assert.IsNull(blocked.Report);

        var excluded = (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single(row => row.PersonId == blocked.PersonId);
        Assert.AreEqual(DeliveryStatus.Excluded, excluded.Status);
        Assert.AreEqual(NoticeExclusionReason.CurrentFactsUnavailable, excluded.ExclusionReason);
        Assert.AreEqual(0, excluded.SmtpAttemptCount);
        Assert.IsFalse(excluded.PreparationReviewRequired);
        Assert.IsNull(excluded.PublicNoticeGrantId);
        Assert.IsNull(excluded.CurrentNoticeScopeCapture);
        Assert.AreEqual("", excluded.NoticeContentCiphertext);

        var repeated = await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        Assert.AreEqual(0, repeated.Queued);
        Assert.AreEqual(0, repeated.HeldReview);
        Assert.AreEqual(0, repeated.HeldBlocked);
        Assert.AreEqual(1, repeated.NotNotified);
    }

    [TestMethod]
    public async Task FreshSameCanonicalAccessChangeQueuesWithoutAdministratorApproval()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 2);
        var first = (await fixture.Store.ReadAsync<Person>("first"))!;
        await fixture.Store.WriteAsync(first with { LibraryAccessInvalidatedAt = batch.NoticesStartedAt!.Value.AddTicks(1) });

        var result = await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        Assert.AreEqual(2, result.Queued);
        var rows = await fixture.Store.ReadAllAsync<ReportDelivery>();
        var captured = rows.Single(row => row.PersonId == "first");
        Assert.AreEqual(DeliveryStatus.Queued, captured.Status);
        Assert.AreEqual(0, captured.SmtpAttemptCount);
        Assert.IsNull(captured.SmtpAttemptedAt);
        Assert.IsNull(captured.SmtpClaimId);
        Assert.IsNotNull(captured.PublicNoticeGrantId);
        Assert.IsNotNull(captured.CurrentNoticeScopeCapture);
        Assert.IsNull(captured.RecipientAcknowledgementId);
        Assert.IsNotNull(captured.NoticeContentCiphertext);
        Assert.IsNull(captured.NextAttemptAt);
        Assert.IsTrue((await fixture.Store.ReadAllAsync<PublicNoticeGrant>()).Any(grant => grant.PersonId == "first"));

        var queuedAuditCount = (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "reports.queued");
        var deliveryIds = rows.Select(row => row.Id).ToArray();
        var grantIds = (await fixture.Store.ReadAllAsync<PublicNoticeGrant>()).Select(grant => grant.Id).ToArray();
        var repeated = await fixture.Reports.QueueAsync(batch.Id, "admin", default);
        Assert.AreEqual(0, repeated.Queued);
        Assert.AreEqual(0, repeated.HeldReview);
        Assert.AreEqual(0, repeated.HeldBlocked);
        Assert.AreEqual(2, repeated.AlreadyPrepared);
        Assert.AreEqual(queuedAuditCount, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "reports.queued"));
        CollectionAssert.AreEqual(deliveryIds, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Select(row => row.Id).ToArray());
        CollectionAssert.AreEqual(grantIds, (await fixture.Store.ReadAllAsync<PublicNoticeGrant>()).Select(grant => grant.Id).ToArray());
        Assert.AreEqual(0, fixture.Sender.Calls);
        var current = (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!;
        Assert.AreEqual(BatchStatus.Notices, current.Status);
        Assert.IsNull(current.NoticesCompletedAt);
        Assert.IsNull(current.DeleteAfter);
        CollectionAssert.AreEqual(batch.NoticeRecipientIds, current.NoticeRecipientIds);
    }

}
