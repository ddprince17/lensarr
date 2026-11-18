using System.Net;
using System.Net.Http.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Extensions.DependencyInjection;

namespace DavidHome.Lensarr.Tests;

[TestClass]
[DoNotParallelize]
public sealed class NoticeQueueEmailTests
{
    [DataTestMethod]
    [DataRow("lowercase@example.test", false)]
    [DataRow("Case.User@Example.TEST", false)]
    [DataRow("  spaced.user@example.test  ", false)]
    [DataRow("  Case.User@Example.TEST  ", false)]
    [DataRow("lowercase@example.test", true)]
    [DataRow("Case.User@Example.TEST", true)]
    [DataRow("  spaced.user@example.test  ", true)]
    [DataRow("  Case.User@Example.TEST  ", true)]
    public async Task FreshOrExplicitlyReviewedUnchangedPlanQueuesAndRetriesRawMailboxWithoutAReviewLoop(string rawEmail, bool prepareRevision)
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var app = new PublicNoticeWebFixture(clock);
        await app.StartAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(app.Data, items: 2, recipientCount: 30, configureRecipient: person => person with
        {
            Email = person.Id == "first" ? rawEmail : person.Id == "recipient-29" ? null : person.Email,
            LibraryAccessInvalidatedAt = clock.Now.AddDays(-2)
        });
        await using var scope = app.Services.CreateAsyncScope();
        var reports = scope.ServiceProvider.GetRequiredService<ReportService>();
        if (prepareRevision)
        {
            var review = await reports.ReviewRecipientsAsync(batch.Id, default);
            Assert.IsTrue(review.CanPrepare);
            var prepared = await reports.PrepareRecipientRevisionAsync(batch.Id, review.Revision, review.Fingerprint, "admin", default);
            Assert.AreEqual(batch.Revision + 1, prepared.Revision);
            CollectionAssert.AreEqual(batch.NoticeRecipientIds, prepared.NoticeRecipientIds);
            batch = prepared;
        }
        using var response = await app.PostAsync($"api/v1/reports/{batch.Id}/send", new { });
        Assert.AreEqual(HttpStatusCode.Accepted, response.StatusCode, await response.Content.ReadAsStringAsync());
        var queued = (await response.Content.ReadFromJsonAsync<NoticeQueueResult>())!;
        Assert.AreEqual(29, queued.Queued);
        Assert.AreEqual(1, queued.ExcludedMissingEmail);
        var deliveries = await app.Data.Store.ReadAllAsync<ReportDelivery>();
        var original = deliveries.Single(delivery => delivery.PersonId == "first");
        Assert.IsTrue(original.Recipient == rawEmail, "The raw canonical contact and immutable envelope must be retained.");
        var grants = (await app.Data.Store.ReadAllAsync<PublicNoticeGrant>()).Select(ModelJson.Change).OrderBy(change => change.Id).ToArray();
        var frozenItems = (await app.Data.Store.ReadAllAsync<PublicNoticeItem>()).Select(ModelJson.Change).OrderBy(change => change.Id).ToArray();
        using var repeated = await app.PostAsync($"api/v1/reports/{batch.Id}/send", new { });
        Assert.AreEqual(HttpStatusCode.Accepted, repeated.StatusCode);
        var unchanged = (await repeated.Content.ReadFromJsonAsync<NoticeQueueResult>())!;
        Assert.AreEqual(0, unchanged.Queued);
        Assert.AreEqual(29, unchanged.AlreadyPrepared);
        Assert.IsTrue(original.NoticeContentCiphertext == (await app.Data.Store.ReadAsync<ReportDelivery>(original.Id))!.NoticeContentCiphertext);
        Assert.AreEqual(0, app.Data.Sender.Calls);
        app.Data.Sender.Send = _ => app.Data.Sender.Delivery!.PersonId == "first"
            ? Task.FromException(new SmtpSubmissionException("Synthetic explicit negative response", false, 550))
            : Task.CompletedTask;
        for (var attempt = 0; attempt < 29; attempt++)
        {
            await reports.SendQueuedAsync(default);
            clock.Now = clock.Now.AddSeconds(3);
        }
        Assert.AreEqual(29, app.Data.Sender.Calls);
        var failed = (await app.Data.Store.ReadAsync<ReportDelivery>(original.Id))!;
        Assert.AreEqual(DeliveryStatus.Failed, failed.Status);
        Assert.AreEqual(1, failed.SmtpAttemptCount);
        var retry = await reports.ReviewFailedAsync(batch.Id, null, default);
        Assert.AreEqual(1, retry.EligibleCount, "The indexed retry row must use the same valid-mailbox comparison.");
        var result = await reports.RetryFailedBatchAsync(batch.Id, retry.Revision, retry.Fingerprint, null, "admin", default);
        Assert.AreEqual(1, result.Queued);
        app.Data.Sender.Send = null;
        clock.Now = clock.Now.AddSeconds(3);
        await reports.SendQueuedAsync(default);
        var accepted = (await app.Data.Store.ReadAsync<ReportDelivery>(original.Id))!;
        Assert.AreEqual(DeliveryStatus.Accepted, accepted.Status);
        Assert.AreEqual(2, accepted.SmtpAttemptCount);
        Assert.IsTrue(original.NoticeContentCiphertext == accepted.NoticeContentCiphertext);
        Assert.IsTrue(original.NoticePreferenceFingerprint == accepted.NoticePreferenceFingerprint);
        Assert.IsTrue(original.PublicNoticeGrantId == accepted.PublicNoticeGrantId);
        Assert.IsTrue((await app.Data.Store.ReadAsync<Person>("first"))!.Email == rawEmail);
        CollectionAssert.AreEqual(grants, (await app.Data.Store.ReadAllAsync<PublicNoticeGrant>()).Select(ModelJson.Change).OrderBy(change => change.Id).ToArray());
        CollectionAssert.AreEqual(frozenItems, (await app.Data.Store.ReadAllAsync<PublicNoticeItem>()).Select(ModelJson.Change).OrderBy(change => change.Id).ToArray());
        var current = (await app.Data.Store.ReadAsync<CleanupBatch>(batch.Id))!;
        Assert.AreEqual(batch.Revision, current.Revision);
        Assert.AreEqual(BatchStatus.Waiting, current.Status);
        Assert.AreEqual(batch.NoticeDays, current.NoticeDays);
        Assert.AreEqual(current.NoticesCompletedAt!.Value.AddDays(batch.NoticeDays), current.DeleteAfter);
    }

    [DataTestMethod]
    [DataRow("different@example.test", "emailMismatch")]
    [DataRow("CASE.USER@EXAMPLE.TEST", "preferencesChanged")]
    public async Task CurrentMailboxOrRawPrivacyChangeDuringRenderingHoldsOnlyThatRecipientWithoutOrphanCapabilities(string changedEmail, string reason)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 2, recipientCount: 30, configureRecipient: person => person with
        {
            Email = person.Id == "first" ? "Case.User@Example.TEST" : person.Id == "recipient-29" ? null : person.Email,
            LibraryAccessInvalidatedAt = fixture.Now.AddDays(-2)
        });
        var originalPlan = ModelJson.Change(batch).Json;
        var mutated = false;
        var renderer = new FakeReportRenderer
        {
            BeforeRender = async () =>
            {
                if (!mutated)
                {
                    mutated = true;
                    var current = (await fixture.Store.ReadAsync<Person>("first"))!;
                    await fixture.Store.WriteAsync(current with { Email = changedEmail });
                }
            }
        };
        await using var process = new NoticeQueueProcess(fixture, renderer);
        var result = await process.Reports.QueueAsync(batch.Id, "admin", default);
        Assert.AreEqual(28, result.Queued);
        Assert.AreEqual(1, result.ExcludedMissingEmail);
        Assert.AreEqual(1, result.HeldReview);
        var held = (await fixture.Store.ReadAllAsync<ReportDelivery>()).Single(delivery => delivery.PersonId == "first");
        Assert.AreEqual(DeliveryStatus.ReviewRequired, held.Status);
        Assert.AreEqual(reason, held.PreparationReason);
        Assert.IsFalse(held.Error!.Contains(changedEmail, StringComparison.Ordinal));
        Assert.AreEqual(0, held.SmtpAttemptCount);
        Assert.IsNull(held.PublicNoticeGrantId);
        Assert.AreEqual("", held.NoticeContentCiphertext);
        Assert.AreEqual(30, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Length);
        Assert.AreEqual(28, (await fixture.Store.ReadAllAsync<PublicNoticeGrant>()).Length);
        Assert.IsFalse((await fixture.Store.ReadAllAsync<PublicNoticeGrant>()).Any(grant => grant.PersonId == "first"));
        Assert.AreEqual(56, (await fixture.Store.ReadAllAsync<PublicNoticeItem>()).Length);
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "reports.queued"));
        var currentPlan = (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!;
        Assert.IsTrue(originalPlan == ModelJson.Change(currentPlan with { NoticeExclusions = batch.NoticeExclusions }).Json);
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

    [DataTestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("not a mailbox")]
    public async Task UnusableContactIsAnExplicitUntouchedExclusionRatherThanTwoMatchingNulls(string? email)
    {
        await using var app = new PublicNoticeWebFixture();
        await app.StartAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(app.Data, items: 1, configureRecipient: person => person.Id == "first" ? person with { Email = email } : person);
        using var response = await app.PostAsync($"api/v1/reports/{batch.Id}/send", new { });
        Assert.AreEqual(HttpStatusCode.Accepted, response.StatusCode);
        var result = (await response.Content.ReadFromJsonAsync<NoticeQueueResult>())!;
        Assert.AreEqual(1, result.Queued);
        Assert.AreEqual(1, result.ExcludedMissingEmail);
        var excluded = (await app.Data.Store.ReadAllAsync<ReportDelivery>()).Single(delivery => delivery.PersonId == "first");
        Assert.AreEqual(DeliveryStatus.Excluded, excluded.Status);
        Assert.AreEqual(NoticeExclusionReason.MissingEmail, excluded.ExclusionReason);
        Assert.AreEqual(0, excluded.SmtpAttemptCount);
        Assert.IsNull(excluded.SmtpClaimId);
        Assert.AreEqual(0, app.Data.Sender.Calls);
    }

    [DataTestMethod]
    [DataRow("Case.User@Example.TEST", "case.user@example.test", true)]
    [DataRow("  case.user@example.test  ", "case.user@example.test", true)]
    [DataRow("first+tag@example.test", "first@example.test", false)]
    [DataRow("first.name@example.test", "firstname@example.test", false)]
    [DataRow("first@example.test", "second@example.test", false)]
    [DataRow(null, null, false)]
    [DataRow("", "", false)]
    [DataRow("invalid", "invalid", false)]
    public void MailboxComparisonUsesExistingNormalizationWithoutAliasCollapsingOrNullMatches(string? first, string? second, bool expected)
    {
        Assert.AreEqual(expected, PersonEmail.SameMailbox(first, second));
        Assert.AreEqual(expected, PersonEmail.SameMailbox(second, first));
    }
}
