using System.Net;
using System.Net.Http.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Extensions.DependencyInjection;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class NoticeRecipientNoSendTests
{
    [TestMethod]
    public async Task ExplicitFreshApprovalQueuesOnlyHeldRecipientPreservesOtherMailAndSupportsItsOriginalCapabilityAndRetry()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var app = new PublicNoticeWebFixture(clock);
        await app.StartAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(app.Data, items: 2);
        var person = (await app.Data.Store.ReadAsync<Person>("first"))! with { LibraryAccessInvalidatedAt = clock.Now };
        await app.Data.Store.WriteAsync(person);
        clock.Now = clock.Now.AddSeconds(1);
        using var queued = await app.PostAsync($"api/v1/reports/{batch.Id}/send", new { });
        Assert.AreEqual(HttpStatusCode.Accepted, queued.StatusCode, await queued.Content.ReadAsStringAsync());
        await using var scope = app.Services.CreateAsyncScope();
        var reports = scope.ServiceProvider.GetRequiredService<ReportService>();
        await reports.SendQueuedAsync(default);
        var accepted = (await app.Data.Store.ReadAllAsync<ReportDelivery>()).Single(row => row.PersonId == "second");
        Assert.AreEqual(DeliveryStatus.Accepted, accepted.Status);
        var originalAccepted = ModelJson.Change(accepted).Json;
        var originalGrant = ModelJson.Change((await app.Data.Store.ReadAllAsync<PublicNoticeGrant>()).Single()).Json;
        var route = $"api/v1/reports/{batch.Id}/recipients/first/review";
        var review = (await app.Admin.GetFromJsonAsync<NoticeHeldRecipientReview>(route))!;
        Assert.IsTrue(review.CanApprove, review.Blocker);
        using var approved = await app.PostAsync(route, new { review.Revision, review.Fingerprint });
        Assert.AreEqual(HttpStatusCode.OK, approved.StatusCode, await approved.Content.ReadAsStringAsync());
        Assert.AreEqual(1, (await app.Data.Store.ReadAllAsync<PublicNoticeGrant>()).Length, "Approval itself cannot mint a capability or queue mail.");
        using var queueHeld = await app.PostAsync($"api/v1/reports/{batch.Id}/send", new { });
        Assert.AreEqual(HttpStatusCode.Accepted, queueHeld.StatusCode, await queueHeld.Content.ReadAsStringAsync());
        Assert.AreEqual(1, (await queueHeld.Content.ReadFromJsonAsync<NoticeQueueResult>())!.Queued);
        var first = (await app.Data.Store.ReadAllAsync<ReportDelivery>()).Single(row => row.PersonId == "first");
        Assert.IsNotNull(first.RecipientAcknowledgementId);
        Assert.AreEqual(originalAccepted, ModelJson.Change((await app.Data.Store.ReadAsync<ReportDelivery>(accepted.Id))!).Json);
        Assert.AreEqual(originalGrant, ModelJson.Change((await app.Data.Store.ReadAsync<PublicNoticeGrant>(accepted.PublicNoticeGrantId!))!).Json);
        using var repeated = await app.PostAsync($"api/v1/reports/{batch.Id}/send", new { });
        Assert.AreEqual(HttpStatusCode.Accepted, repeated.StatusCode, await repeated.Content.ReadAsStringAsync());
        var repeatedResult = (await repeated.Content.ReadFromJsonAsync<NoticeQueueResult>())!;
        Assert.AreEqual(0, repeatedResult.Queued);
        Assert.AreEqual(2, repeatedResult.AlreadyPrepared);
        Assert.AreEqual(2, (await app.Data.Store.ReadAllAsync<PublicNoticeGrant>()).Length);
        Assert.AreEqual(first.NoticeContentCiphertext, (await app.Data.Store.ReadAsync<ReportDelivery>(first.Id))!.NoticeContentCiphertext);
        var mail = app.Protection.ReadMail(first.NoticeContentCiphertext);
        using var client = app.PublicClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", mail.Token);
        using var read = await client.GetAsync("notice/items");
        Assert.AreEqual(HttpStatusCode.OK, read.StatusCode);
        app.Data.Sender.Send = _ => Task.FromException(new SmtpSubmissionException("Synthetic explicit permanent negative response", false, 550));
        clock.Now = clock.Now.AddSeconds(3);
        await reports.SendQueuedAsync(default);
        Assert.AreEqual(DeliveryStatus.Failed, (await app.Data.Store.ReadAsync<ReportDelivery>(first.Id))!.Status);
        var retry = await reports.ReviewFailedAsync(batch.Id, null, default);
        Assert.AreEqual(1, retry.EligibleCount, "An approved envelope must retain failed-only retry under its same immutable body and capability.");
        await reports.RetryFailedBatchAsync(batch.Id, retry.Revision, retry.Fingerprint, null, "admin", default);
        app.Data.Sender.Send = null;
        clock.Now = clock.Now.AddSeconds(3);
        await reports.SendQueuedAsync(default);
        var final = (await app.Data.Store.ReadAsync<ReportDelivery>(first.Id))!;
        Assert.AreEqual(DeliveryStatus.Accepted, final.Status);
        Assert.AreEqual(first.NoticeContentCiphertext, final.NoticeContentCiphertext);
        Assert.AreEqual(first.PublicNoticeGrantId, final.PublicNoticeGrantId);
        Assert.AreEqual(first.RecipientAcknowledgementId, final.RecipientAcknowledgementId);
        using var keep = new HttpRequestMessage(HttpMethod.Post, "notice/keep-requests")
        {
            Content = JsonContent.Create(new { Position = 0, Reason = "Please retain this synthetic movie" })
        };
        keep.Headers.Add("X-Notice-Keep-Proof", mail.KeepProof);
        keep.Headers.Add("Origin", new Uri(app.BaseUrl).GetLeftPart(UriPartial.Authority));
        using var requested = await client.SendAsync(keep);
        Assert.AreEqual(HttpStatusCode.OK, requested.StatusCode, await requested.Content.ReadAsStringAsync());
        await app.Data.Store.WriteAsync(person with { LibraryAccessInvalidatedAt = clock.Now.AddSeconds(1) });
        await app.Data.Store.WriteAsync(person);
        using var revoked = await client.GetAsync("notice/items");
        Assert.AreEqual(HttpStatusCode.NotFound, revoked.StatusCode, "Restoring old fields cannot revive the approval or its newly issued capability.");
        Assert.IsNotNull(await app.Data.Store.ReadAsync<NoticeRecipientAcknowledgementRevocation>(first.RecipientAcknowledgementId!));
    }

    [TestMethod]
    public async Task DelayedFinalNoSendResolvesOnlyItsObligationAndWorkerStartsOriginalDurationFromLastResolution()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var app = new PublicNoticeWebFixture(clock);
        await app.StartAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(app.Data, items: 2);
        var person = (await app.Data.Store.ReadAsync<Person>("first"))!;
        await app.Data.Store.WriteAsync(person with { LibraryAccessInvalidatedAt = clock.Now });
        clock.Now = clock.Now.AddSeconds(1);
        using var queued = await app.PostAsync($"api/v1/reports/{batch.Id}/send", new { });
        Assert.AreEqual(HttpStatusCode.Accepted, queued.StatusCode, await queued.Content.ReadAsStringAsync());
        await using var scope = app.Services.CreateAsyncScope();
        var reports = scope.ServiceProvider.GetRequiredService<ReportService>();
        await reports.SendQueuedAsync(default);
        var accepted = (await app.Data.Store.ReadAllAsync<ReportDelivery>()).Single(row => row.PersonId == "second");
        Assert.AreEqual(DeliveryStatus.Accepted, accepted.Status);
        var acceptedJson = ModelJson.Change(accepted).Json;
        var grantState = (await app.Data.Store.ReadAllAsync<PublicNoticeGrant>()).Select(ModelJson.Change).ToArray();
        var itemState = (await app.Data.Store.ReadAllAsync<PublicNoticeItem>()).Select(ModelJson.Change).ToArray();
        clock.Now = clock.Now.AddHours(2);
        var route = $"api/v1/reports/{batch.Id}/recipients/first";
        var review = (await app.Admin.GetFromJsonAsync<NoticeHeldRecipientReview>(route + "/review"))!;
        Assert.IsTrue(review.CanExclude, review.Blocker);
        using var excluded = await app.PostAsync(route + "/exclude", new { review.Revision, review.Fingerprint, Reason = "Explicit synthetic No Send decision" });
        Assert.AreEqual(HttpStatusCode.OK, excluded.StatusCode, await excluded.Content.ReadAsStringAsync());
        var status = (await excluded.Content.ReadFromJsonAsync<NoticeRecipientStatus>(ModelJson.Options))!;
        Assert.AreEqual(DeliveryStatus.Excluded, status.DeliveryStatus);
        var current = (await app.Data.Store.ReadAsync<CleanupBatch>(batch.Id))!;
        Assert.AreEqual(BatchStatus.Notices, current.Status);
        Assert.IsNull(current.NoticesCompletedAt);
        Assert.IsNull(current.DeleteAfter);
        var held = (await app.Data.Store.ReadAllAsync<ReportDelivery>()).Single(row => row.PersonId == "first");
        Assert.AreEqual(NoticeExclusionReason.AdministratorDecision, held.ExclusionReason);
        Assert.AreEqual(0, held.SmtpAttemptCount);
        Assert.IsNull(held.PublicNoticeGrantId);
        Assert.AreEqual("", held.NoticeContentCiphertext);
        var page = (await app.Admin.GetFromJsonAsync<NoticeDeliveryPage>($"api/v1/reports/deliveries?batch={batch.Id}", ModelJson.Options))!;
        var notNotified = page.Items.Single(row => row.Id == held.Id);
        Assert.AreEqual(person.Name, notNotified.RecipientName);
        Assert.AreEqual(person.Email, notNotified.Recipient, "A valid current address on a No Send row must not be mislabeled as no email.");
        Assert.AreEqual("", (await app.Data.Store.ReadAsync<ReportDelivery>(held.Id))!.Recipient, "The read projection must not rewrite an envelope or fabricate a sending destination.");
        Assert.AreEqual(acceptedJson, ModelJson.Change((await app.Data.Store.ReadAsync<ReportDelivery>(accepted.Id))!).Json);
        CollectionAssert.AreEqual(grantState, (await app.Data.Store.ReadAllAsync<PublicNoticeGrant>()).Select(ModelJson.Change).ToArray());
        CollectionAssert.AreEqual(itemState, (await app.Data.Store.ReadAllAsync<PublicNoticeItem>()).Select(ModelJson.Change).ToArray());
        clock.Now = clock.Now.AddMinutes(1);
        await reports.SendQueuedAsync(default);
        current = (await app.Data.Store.ReadAsync<CleanupBatch>(batch.Id))!;
        Assert.AreEqual(BatchStatus.Waiting, current.Status);
        Assert.AreEqual(held.ExcludedAt, current.NoticesCompletedAt);
        Assert.AreEqual(held.ExcludedAt!.Value.AddDays(batch.NoticeDays), current.DeleteAfter);
        CollectionAssert.AreEqual(batch.NoticeRecipientIds, current.NoticeRecipientIds);
        Assert.AreEqual(batch.Revision, current.Revision);
        Assert.AreEqual(1, app.Data.Sender.Calls);
        Assert.AreEqual(1, (await app.Data.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "notice.recipient.not-notified"));
    }

    [TestMethod]
    public async Task AllExplicitlyExcludedRecipientsRemainNoticesWithoutADeadlineOrSMTPAcceptance()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var app = new PublicNoticeWebFixture(clock);
        await app.StartAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(app.Data, items: 1);
        foreach (var person in await app.Data.Store.ReadAllAsync<Person>())
        {
            await app.Data.Store.WriteAsync(person with { LibraryAccessInvalidatedAt = clock.Now });
        }
        clock.Now = clock.Now.AddSeconds(1);
        using var queued = await app.PostAsync($"api/v1/reports/{batch.Id}/send", new { });
        Assert.AreEqual(HttpStatusCode.Accepted, queued.StatusCode, await queued.Content.ReadAsStringAsync());
        foreach (var id in batch.NoticeRecipientIds)
        {
            var route = $"api/v1/reports/{batch.Id}/recipients/{id}";
            var review = (await app.Admin.GetFromJsonAsync<NoticeHeldRecipientReview>(route + "/review"))!;
            using var excluded = await app.PostAsync(route + "/exclude", new { review.Revision, review.Fingerprint, Reason = "Explicit synthetic No Send decision" });
            Assert.AreEqual(HttpStatusCode.OK, excluded.StatusCode, await excluded.Content.ReadAsStringAsync());
        }
        await using var scope = app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ReportService>().SendQueuedAsync(default);
        var current = (await app.Data.Store.ReadAsync<CleanupBatch>(batch.Id))!;
        Assert.AreEqual(BatchStatus.Notices, current.Status);
        Assert.IsNull(current.NoticesCompletedAt);
        Assert.IsNull(current.DeleteAfter);
        Assert.AreEqual(0, app.Data.Sender.Calls);
        Assert.AreEqual(0, (await app.Data.Store.ReadAllAsync<PublicNoticeGrant>()).Length);
    }
}
