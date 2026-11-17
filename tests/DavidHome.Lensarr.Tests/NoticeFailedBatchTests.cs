using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class NoticeFailedBatchTests
{
    [TestMethod]
    public async Task ExplicitHundredEnvelopeReviewQueuesOnlyEligibleFailuresAndRequiresANextBatchAction()
    {
        await using var fixture = new TestFixture();
        var (batch, deliveries) = await PrepareAsync(fixture, 105);
        await fixture.Store.WriteAsync(deliveries[0] with { SentAt = fixture.Now });
        await fixture.Store.WriteAsync(deliveries[1] with { SmtpAttemptCount = null });
        var before = JsonSerializer.Serialize(await fixture.Store.ReadAllAsync<ReportDelivery>(), ModelJson.Options);
        var beforePlan = ModelJson.Change((await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!).Json;
        var grants = JsonSerializer.Serialize(await fixture.Store.ReadAllAsync<PublicNoticeGrant>(), ModelJson.Options);
        var review = await fixture.Reports.ReviewFailedAsync(batch.Id, null, default);
        Assert.AreEqual(100, review.Items.Length);
        Assert.AreEqual(98, review.EligibleCount);
        Assert.AreEqual(2, review.BlockedCount);
        Assert.AreEqual(5, review.RemainingFailedCount);
        Assert.IsNotNull(review.NextAfterId);
        Assert.IsTrue(review.Items.All(item => item.RecipientName.Length > 0 && item.Recipient.EndsWith("@example.test", StringComparison.Ordinal)));
        Assert.IsTrue(before == JsonSerializer.Serialize(await fixture.Store.ReadAllAsync<ReportDelivery>(), ModelJson.Options), "Review must not change delivery state.");
        var repeatedReview = await fixture.Reports.ReviewFailedAsync(batch.Id, null, default);
        Assert.AreEqual(review.Fingerprint, repeatedReview.Fingerprint);
        var queued = await fixture.Reports.RetryFailedBatchAsync(batch.Id, review.Revision, review.Fingerprint, null, "administrator", default);
        Assert.AreEqual(98, queued.Queued);
        Assert.AreEqual(2, queued.Blocked);
        Assert.AreEqual(5, queued.RemainingFailedCount);
        var current = await fixture.Store.ReadAllAsync<ReportDelivery>();
        Assert.AreEqual(98, current.Count(delivery => delivery.Status == DeliveryStatus.Queued));
        Assert.AreEqual(7, current.Count(delivery => delivery.Status == DeliveryStatus.Failed));
        foreach (var row in current.Where(delivery => delivery.Status == DeliveryStatus.Queued))
        {
            var original = deliveries.Single(delivery => delivery.Id == row.Id);
            Assert.AreEqual(original.SmtpAttemptCount, row.SmtpAttemptCount);
            Assert.AreEqual(row.SmtpAttemptCount, row.SmtpCycleStartAttemptCount);
            Assert.AreEqual(original.SmtpClaimId, row.SmtpClaimId);
            Assert.IsTrue(original.NoticeContentCiphertext == row.NoticeContentCiphertext, "Retry reuses the exact protected envelope.");
            Assert.AreEqual(original.PublicNoticeGrantId, row.PublicNoticeGrantId);
        }
        var next = await fixture.Reports.ReviewFailedAsync(batch.Id, review.NextAfterId, default);
        Assert.AreEqual(5, next.EligibleCount);
        Assert.AreEqual(0, next.RemainingFailedCount);
        var nextQueued = await fixture.Reports.RetryFailedBatchAsync(batch.Id, next.Revision, next.Fingerprint, review.NextAfterId, "administrator", default);
        Assert.AreEqual(5, nextQueued.Queued);
        Assert.AreEqual(2, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Count(delivery => delivery.Status == DeliveryStatus.Failed));
        Assert.IsTrue(beforePlan == ModelJson.Change((await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!).Json);
        Assert.IsTrue(grants == JsonSerializer.Serialize(await fixture.Store.ReadAllAsync<PublicNoticeGrant>(), ModelJson.Options), "Retry must not mint or rewrite capabilities.");
        Assert.AreEqual(2, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "notice.failed-retry.queued"));
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

    [DataTestMethod]
    [DataRow("accepted")]
    [DataRow("uncertain")]
    [DataRow("attempt")]
    [DataRow("privacy")]
    [DataRow("source")]
    [DataRow("revision")]
    [DataRow("cancel")]
    public async Task ChangedReviewCannotQueueAPartialOrDifferentFailedSet(string change)
    {
        await using var fixture = new TestFixture();
        var (batch, deliveries) = await PrepareAsync(fixture, 3);
        var review = await fixture.Reports.ReviewFailedAsync(batch.Id, null, default);
        Assert.AreEqual(3, review.EligibleCount);
        var first = deliveries[0];
        if (change == "accepted")
        {
            await fixture.Store.WriteAsync(first with { Status = DeliveryStatus.Accepted, SentAt = fixture.Now });
        }
        else if (change == "uncertain")
        {
            await fixture.Store.WriteAsync(first with { Status = DeliveryStatus.Uncertain });
        }
        else if (change == "attempt")
        {
            await fixture.Store.WriteAsync(first with { SmtpAttemptCount = first.SmtpAttemptCount + 1 });
        }
        else if (change == "privacy")
        {
            var person = (await fixture.Store.ReadAsync<Person>(first.PersonId))!;
            await fixture.Store.WriteAsync(person with { ReportEnabled = false });
        }
        else if (change == "source")
        {
            var source = (await fixture.Store.ReadAllAsync<SourceItem>()).Single();
            await fixture.Store.WriteAsync(source with { Files = [new("/changed/physical-copy.mkv", 1000)] });
        }
        else if (change == "revision")
        {
            await fixture.Store.WriteAsync(batch with { Revision = batch.Revision + 1 });
        }
        else
        {
            await fixture.Workflow.CancelAsync(batch.Id, "administrator", default);
        }
        var before = JsonSerializer.Serialize(await fixture.Store.ReadAllAsync<ReportDelivery>(), ModelJson.Options);
        var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Reports.RetryFailedBatchAsync(batch.Id, review.Revision, review.Fingerprint, null, "administrator", default));
        Assert.AreEqual(409, error.StatusCode);
        Assert.IsTrue(before == JsonSerializer.Serialize(await fixture.Store.ReadAllAsync<ReportDelivery>(), ModelJson.Options));
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "notice.failed-retry.queued"));
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

    [TestMethod]
    public async Task NormalAuthenticatedHttpReviewIsReadOnlyAndExplicitCsrfProtectedConfirmationReturns202WithoutSmtp()
    {
        await using var fixture = new PublicNoticeWebFixture();
        await fixture.StartAsync();
        var (batch, _) = await fixture.QueueAsync(items: 1);
        var deliveries = await fixture.Data.Store.ReadAllAsync<ReportDelivery>();
        await fixture.Data.Store.WriteManyAsync(deliveries.Select(delivery => delivery with { Status = DeliveryStatus.Failed }));
        using var guest = fixture.PublicClient();
        using var unauthenticated = await guest.GetAsync($"api/v1/reports/{batch.Id}/failed-retry");
        Assert.AreEqual(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);
        var review = (await fixture.Admin.GetFromJsonAsync<NoticeRetryReview>($"api/v1/reports/{batch.Id}/failed-retry"))!;
        Assert.AreEqual(2, review.EligibleCount);
        Assert.IsTrue((await fixture.Data.Store.ReadAllAsync<ReportDelivery>()).All(delivery => delivery.Status == DeliveryStatus.Failed));
        var input = new { expectedRevision = review.Revision, fingerprint = review.Fingerprint, confirmation = "RETRY FAILED NOTICES" };
        using var noCsrf = await fixture.Admin.PostAsJsonAsync($"api/v1/reports/{batch.Id}/failed-retry", input);
        Assert.AreEqual(HttpStatusCode.BadRequest, noCsrf.StatusCode);
        Assert.IsTrue((await fixture.Data.Store.ReadAllAsync<ReportDelivery>()).All(delivery => delivery.Status == DeliveryStatus.Failed));
        var adminSession = await fixture.Admin.GetFromJsonAsync<JsonElement>("api/v1/auth/session");
        using var create = new HttpRequestMessage(HttpMethod.Put, "api/v1/accounts/retry-viewer")
        {
            Content = JsonContent.Create(new { username = "retry-viewer", password = "test-viewer-password-123", role = "viewer", personId = "first", disabled = false })
        };
        create.Headers.Add("X-CSRF-TOKEN", adminSession.GetProperty("csrf").GetString());
        using var created = await fixture.Admin.SendAsync(create);
        Assert.AreEqual(HttpStatusCode.OK, created.StatusCode);
        using var viewer = new HttpClient(new HttpClientHandler { CookieContainer = new CookieContainer() }) { BaseAddress = new Uri(fixture.BaseUrl) };
        var viewerSession = await viewer.GetFromJsonAsync<JsonElement>("api/v1/auth/session");
        using var login = new HttpRequestMessage(HttpMethod.Post, "api/v1/auth/login")
        {
            Content = JsonContent.Create(new { username = "retry-viewer", password = "test-viewer-password-123" })
        };
        login.Headers.Add("X-CSRF-TOKEN", viewerSession.GetProperty("csrf").GetString());
        using var signedIn = await viewer.SendAsync(login);
        Assert.AreEqual(HttpStatusCode.OK, signedIn.StatusCode);
        using var deniedReview = await viewer.GetAsync($"api/v1/reports/{batch.Id}/failed-retry");
        Assert.AreEqual(HttpStatusCode.Forbidden, deniedReview.StatusCode);
        using var deniedStatus = await viewer.GetAsync($"api/v1/reports/deliveries?batch={batch.Id}");
        Assert.AreEqual(HttpStatusCode.Forbidden, deniedStatus.StatusCode);
        viewerSession = await viewer.GetFromJsonAsync<JsonElement>("api/v1/auth/session");
        using var forbiddenWrite = new HttpRequestMessage(HttpMethod.Post, $"api/v1/reports/{batch.Id}/failed-retry") { Content = JsonContent.Create(input) };
        forbiddenWrite.Headers.Add("X-CSRF-TOKEN", viewerSession.GetProperty("csrf").GetString());
        using var deniedWrite = await viewer.SendAsync(forbiddenWrite);
        Assert.AreEqual(HttpStatusCode.Forbidden, deniedWrite.StatusCode);
        using var stale = await fixture.PostAsync($"api/v1/reports/{batch.Id}/failed-retry", new { expectedRevision = review.Revision, fingerprint = new string('0', 64), confirmation = "RETRY FAILED NOTICES" });
        Assert.AreEqual(HttpStatusCode.Conflict, stale.StatusCode);
        using var queued = await fixture.PostAsync($"api/v1/reports/{batch.Id}/failed-retry", input);
        Assert.AreEqual(HttpStatusCode.Accepted, queued.StatusCode);
        Assert.AreEqual(2, (await queued.Content.ReadFromJsonAsync<NoticeRetryQueueResult>())!.Queued);
        using var repeated = await fixture.PostAsync($"api/v1/reports/{batch.Id}/failed-retry", input);
        Assert.AreEqual(HttpStatusCode.Conflict, repeated.StatusCode);
        Assert.AreEqual(0, fixture.Data.Sender.Calls);
        Assert.IsTrue((await fixture.Data.Store.ReadAllAsync<ReportDelivery>()).All(delivery => delivery.Status == DeliveryStatus.Queued && delivery.SmtpAttemptCount == 0));
    }

    private static async Task<(CleanupBatch Batch, ReportDelivery[] Deliveries)> PrepareAsync(TestFixture fixture, int count)
    {
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1, recipientCount: count);
        await fixture.Reports.QueueAsync(batch.Id, "administrator", default);
        var deliveries = (await fixture.Store.ReadAllAsync<ReportDelivery>()).Select(delivery => delivery with
        {
            Status = DeliveryStatus.Failed,
            SmtpAttemptCount = 5,
            SmtpAttemptedAt = fixture.Clock.GetUtcNow(),
            SmtpFailureReason = SmtpFailureReason.Message,
            SmtpStatusCode = 550,
            SmtpClaimId = "prior-" + delivery.Id
        }).OrderBy(delivery => delivery.Id, StringComparer.Ordinal).ToArray();
        await fixture.Store.WriteManyAsync(deliveries);
        return (batch, deliveries);
    }
}
