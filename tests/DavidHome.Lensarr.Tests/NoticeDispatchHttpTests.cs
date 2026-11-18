using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class NoticeDispatchHttpTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task HundredRecipientsQueueBeforeBlockedSmtpAndKeepDecisionAndReadRemainResponsive()
    {
        await using var fixture = new PublicNoticeWebFixture { RunNoticeDelivery = true };
        await fixture.StartAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture.Data, items: 1, recipientCount: 101);
        var withoutEmail = (await fixture.Data.Store.ReadAsync<Person>("recipient-100"))!;
        await fixture.Data.Store.WriteAsync(withoutEmail with { Name = "Named recipient without email", Email = null });
        var settings = (await fixture.Data.Store.ReadAsync<AppSettings>("settings"))!;
        await fixture.Data.Store.WriteAsync(settings with { ApplicationUrl = fixture.BaseUrl.TrimEnd('/') });
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Data.Sender.Send = ct =>
        {
            entered.TrySetResult();
            return release.Task.WaitAsync(ct);
        };
        try
        {
            var timer = Stopwatch.StartNew();
            using var queued = await fixture.PostAsync($"api/v1/reports/{batch.Id}/send", new { }).WaitAsync(TimeSpan.FromSeconds(10));
            var preparationMs = timer.Elapsed.TotalMilliseconds;
            Assert.AreEqual(HttpStatusCode.Accepted, queued.StatusCode);
            var result = await queued.Content.ReadFromJsonAsync<NoticeQueueResult>();
            Assert.AreEqual(100, result!.Queued);
            Assert.AreEqual(1, result.ExcludedMissingEmail);
            Assert.IsFalse(release.Task.IsCompleted);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var deliveries = await fixture.Data.Store.ReadAllAsync<ReportDelivery>();
            var sending = deliveries.Single(delivery => delivery.Status == DeliveryStatus.Sending);
            var excluded = deliveries.Single(delivery => delivery.Status == DeliveryStatus.Excluded);
            Assert.AreEqual("Named recipient without email", excluded.RecipientName);
            Assert.AreEqual(0, excluded.SmtpAttemptCount);
            Assert.AreEqual(1, fixture.Data.Sender.Calls);
            var mail = fixture.Protection.ReadMail(sending.NoticeContentCiphertext);
            using var client = fixture.PublicClient();
            using var request = new HttpRequestMessage(HttpMethod.Post, "notice/keep-requests")
            {
                Content = JsonContent.Create(new { position = 0, reason = "Please keep this feature." })
            };
            request.Headers.Add("Authorization", "Bearer " + mail.Token);
            request.Headers.Add("X-Notice-Keep-Proof", mail.KeepProof);
            request.Headers.Add("Origin", new Uri(fixture.BaseUrl).GetLeftPart(UriPartial.Authority));
            request.Headers.Add("Sec-Fetch-Site", "same-origin");
            using var submitted = await client.SendAsync(request).WaitAsync(TimeSpan.FromSeconds(2));
            submitted.EnsureSuccessStatusCode();
            var keepId = Identity.For(batch.Id, batch.Targets.Single().ItemKey, sending.PersonId);
            var keep = (await fixture.Data.Store.ReadAsync<KeepRequest>(keepId))!;
            timer.Restart();
            using var decision = await fixture.PostAsync($"api/v1/keep-requests/{keepId}/decision", new { decision = "accepted", expectedVersion = keep.DecisionVersion, expectedPlanRevision = batch.Revision }).WaitAsync(TimeSpan.FromSeconds(2));
            var decisionMs = timer.Elapsed.TotalMilliseconds;
            decision.EnsureSuccessStatusCode();
            Assert.IsTrue(decisionMs < 1000, "The admin keep decision must not await SMTP.");
            timer.Restart();
            using var read = await fixture.Admin.GetAsync("api/v1/reports/deliveries?pageSize=24").WaitAsync(TimeSpan.FromSeconds(2));
            var readMs = timer.Elapsed.TotalMilliseconds;
            read.EnsureSuccessStatusCode();
            Assert.IsTrue(readMs < 1000, "Ordinary status reads must remain responsive during SMTP.");
            await fixture.Data.Store.WriteAsync(new Protection { Id = "unrelated-preservation", Name = "Unrelated synthetic rule", ItemKey = "not-selected" });
            var session = await fixture.Admin.GetFromJsonAsync<JsonElement>("api/v1/auth/session");
            using var removal = new HttpRequestMessage(HttpMethod.Delete, "api/v1/exceptions/unrelated-preservation");
            removal.Headers.Add("X-CSRF-TOKEN", session.GetProperty("csrf").GetString());
            timer.Restart();
            using var removed = await fixture.Admin.SendAsync(removal).WaitAsync(TimeSpan.FromSeconds(2));
            var removalMs = timer.Elapsed.TotalMilliseconds;
            removed.EnsureSuccessStatusCode();
            Assert.IsTrue(removalMs < 1000, "Preservation removal must not await SMTP.");
            Assert.IsNull(await fixture.Data.Store.ReadAsync<Protection>("unrelated-preservation"));
            Assert.AreEqual("accepted", (await fixture.Data.Store.ReadAsync<KeepRequest>(keepId))!.Status);
            Assert.IsFalse(release.Task.IsCompleted);
            Assert.AreEqual(1, fixture.Data.Sender.Calls);
            Assert.IsNull((await fixture.Data.Store.ReadAsync<CleanupBatch>(batch.Id))!.NoticesCompletedAt);
            TestContext.WriteLine(JsonSerializer.Serialize(new { recipients = 101, queued = 100, excluded = 1, queuePreparationHttpMs = preparationMs, keepDecisionHttpMs = decisionMs, statusReadHttpMs = readMs, preservationDeleteHttpMs = removalMs, smtpReleased = false }));
        }
        finally
        {
            release.TrySetResult();
        }
    }
}
