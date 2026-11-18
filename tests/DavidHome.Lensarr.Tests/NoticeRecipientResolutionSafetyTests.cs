using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class NoticeRecipientResolutionSafetyTests
{
    [DataTestMethod]
    [DataRow("unknownAttempt")]
    [DataRow("sending")]
    [DataRow("accepted")]
    [DataRow("uncertain")]
    [DataRow("oldRevisionUnknown")]
    [DataRow("orphanClaim")]
    [DataRow("aliasClaim")]
    [DataRow("capReference")]
    [DataRow("revokedCap")]
    [DataRow("cancelled")]
    [DataRow("waiting")]
    [DataRow("executing")]
    [DataRow("completed")]
    public async Task AnyHistoricalOrIrreversibleEvidenceBlocksBothReplacementActionsWithoutMutatingOthers(string change)
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var app = new PublicNoticeWebFixture(clock);
        await app.StartAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(app.Data, items: 1);
        var person = (await app.Data.Store.ReadAsync<Person>("first"))!;
        await app.Data.Store.WriteAsync(person with { LibraryAccessInvalidatedAt = clock.Now });
        clock.Now = clock.Now.AddSeconds(1);
        using var queued = await app.PostAsync($"api/v1/reports/{batch.Id}/send", new { });
        Assert.AreEqual(HttpStatusCode.Accepted, queued.StatusCode, await queued.Content.ReadAsStringAsync());
        var held = (await app.Data.Store.ReadAllAsync<ReportDelivery>()).Single(row => row.PersonId == "first");
        var hasHistory = true;
        switch (change)
        {
            case "unknownAttempt":
                await app.Data.Store.WriteAsync(held with { SmtpAttemptCount = null });
                break;
            case "sending":
            case "accepted":
            case "uncertain":
                await app.Data.Store.WriteAsync(held with { Status = Enum.Parse<DeliveryStatus>(change, true), SmtpAttemptCount = 1, SmtpAttemptedAt = clock.Now });
                break;
            case "oldRevisionUnknown":
                await app.Data.Store.WriteAsync(held with { Id = "old-revision-outbox", BatchRevision = batch.Revision - 1, SmtpAttemptCount = null });
                break;
            case "orphanClaim":
            case "aliasClaim":
                var alias = change == "aliasClaim" ? "old-captured-alias" : "first";
                if (change == "aliasClaim")
                {
                    await app.Data.Store.WriteAsync(new Person { Id = alias, Name = "Synthetic alias", MergedIntoId = "first" });
                }
                await app.Data.Store.WriteAsync(new AuditEntry
                {
                    Actor = "notice-worker",
                    At = clock.Now,
                    Action = "notice.smtp.claimed",
                    Detail = JsonSerializer.Serialize(new { BatchId = batch.Id, PersonId = alias, DeliveryId = "orphan-durable-claim" }, ModelJson.Options)
                });
                break;
            case "capReference":
                await app.Data.Store.WriteAsync(held with { Id = "old-cap-outbox", BatchRevision = batch.Revision - 1, PublicNoticeGrantId = new string('a', 64) });
                break;
            case "revokedCap":
                await app.Data.Store.WriteAsync(new PublicNoticeGrant
                {
                    Id = new string('b', 64),
                    BatchId = batch.Id,
                    Revision = batch.Revision - 1,
                    PersonId = "first",
                    NoticesStartedAt = batch.NoticesStartedAt!.Value,
                    NoticeDays = batch.NoticeDays,
                    PreferenceFingerprint = "historical-private-scope"
                });
                await app.Data.Store.WriteAsync((await app.Data.Store.ReadAsync<Person>("first"))! with { Name = "Synthetic current name" });
                break;
            case "cancelled":
                hasHistory = false;
                await app.Data.Store.WriteAsync(new CleanupCancellation { Id = batch.Id, Revision = batch.Revision, RequestedAt = clock.Now });
                break;
            case "waiting":
                hasHistory = false;
                await app.Data.Store.WriteAsync(batch with { Status = BatchStatus.Waiting, NoticesCompletedAt = clock.Now, DeleteAfter = clock.Now.AddDays(batch.NoticeDays) });
                break;
            case "executing":
            case "completed":
                hasHistory = false;
                await app.Data.Store.WriteAsync(batch with { Status = Enum.Parse<BatchStatus>(change, true) });
                break;
        }
        var route = $"api/v1/reports/{batch.Id}/recipients/first";
        var beforeBatch = ModelJson.Change((await app.Data.Store.ReadAsync<CleanupBatch>(batch.Id))!).Json;
        var beforeRows = (await app.Data.Store.ReadAllAsync<ReportDelivery>()).Select(ModelJson.Change).ToArray();
        var beforeGrants = (await app.Data.Store.ReadAllAsync<PublicNoticeGrant>()).Select(ModelJson.Change).ToArray();
        var beforeAudit = (await app.Data.Store.ReadAllAsync<AuditEntry>()).Length;
        var review = (await app.Admin.GetFromJsonAsync<NoticeHeldRecipientReview>(route + "/review"))!;
        Assert.IsFalse(review.CanApprove);
        Assert.IsFalse(review.CanExclude);
        Assert.IsNotNull(review.Blocker);
        var page = (await app.Admin.GetFromJsonAsync<NoticeRecipientPage>($"api/v1/reports/{batch.Id}/recipient-status?pageSize=10", ModelJson.Options))!;
        var row = page.Items.Single(row => row.PersonId == "first");
        Assert.IsFalse(row.CanApprove);
        Assert.IsFalse(row.CanExclude);
        Assert.AreEqual(hasHistory, row.HasDeliveryHistory);
        using var approved = await app.PostAsync(route + "/review", new { review.Revision, review.Fingerprint });
        Assert.AreEqual(HttpStatusCode.Conflict, approved.StatusCode, await approved.Content.ReadAsStringAsync());
        using var excluded = await app.PostAsync(route + "/exclude", new { review.Revision, review.Fingerprint, Reason = "This must not erase historical evidence" });
        Assert.AreEqual(HttpStatusCode.Conflict, excluded.StatusCode, await excluded.Content.ReadAsStringAsync());
        Assert.AreEqual(beforeBatch, ModelJson.Change((await app.Data.Store.ReadAsync<CleanupBatch>(batch.Id))!).Json);
        CollectionAssert.AreEqual(beforeRows, (await app.Data.Store.ReadAllAsync<ReportDelivery>()).Select(ModelJson.Change).ToArray());
        CollectionAssert.AreEqual(beforeGrants, (await app.Data.Store.ReadAllAsync<PublicNoticeGrant>()).Select(ModelJson.Change).ToArray());
        Assert.AreEqual(beforeAudit, (await app.Data.Store.ReadAllAsync<AuditEntry>()).Length);
        Assert.AreEqual(0, (await app.Data.Store.ReadAllAsync<NoticeRecipientAcknowledgement>()).Length);
        Assert.AreEqual(0, app.Data.Sender.Calls);
    }

    [DataTestMethod]
    [DataRow("denied")]
    [DataRow("stale")]
    [DataRow("merged")]
    [DataRow("marker")]
    [DataRow("disabled")]
    public async Task CurrentBlockersCannotApproveAccessButExplicitNoSendDoesNotGrantAnyAuthority(string change)
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var app = new PublicNoticeWebFixture(clock);
        await app.StartAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(app.Data, items: 1);
        var person = (await app.Data.Store.ReadAsync<Person>("first"))!;
        await app.Data.Store.WriteAsync(person with { LibraryAccessInvalidatedAt = clock.Now });
        clock.Now = clock.Now.AddSeconds(1);
        using var queued = await app.PostAsync($"api/v1/reports/{batch.Id}/send", new { });
        Assert.AreEqual(HttpStatusCode.Accepted, queued.StatusCode);
        person = (await app.Data.Store.ReadAsync<Person>("first"))!;
        await app.Data.Store.WriteAsync(change switch
        {
            "denied" => person with { LibraryAccessConfirmed = false, AllowedLibraryIds = [] },
            "stale" => person with { LibraryGrants = [new("plex:movies", clock.Now.AddTicks(-1))] },
            "merged" => person with { MergedIntoId = "unavailable-destination" },
            "marker" => person with { IsSystemIdentity = true },
            _ => person with { ReportEnabled = false }
        });
        var route = $"api/v1/reports/{batch.Id}/recipients/first";
        var review = (await app.Admin.GetFromJsonAsync<NoticeHeldRecipientReview>(route + "/review"))!;
        Assert.IsFalse(review.CanApprove);
        Assert.IsTrue(review.CanExclude, review.Blocker);
        using var rejected = await app.PostAsync(route + "/review", new { review.Revision, review.Fingerprint });
        Assert.AreEqual(HttpStatusCode.Conflict, rejected.StatusCode);
        using var excluded = await app.PostAsync(route + "/exclude", new { review.Revision, review.Fingerprint, Reason = "Explicit synthetic no-notification decision" });
        Assert.AreEqual(HttpStatusCode.OK, excluded.StatusCode, await excluded.Content.ReadAsStringAsync());
        Assert.AreEqual(0, (await app.Data.Store.ReadAllAsync<NoticeRecipientAcknowledgement>()).Length);
        Assert.IsFalse((await app.Data.Store.ReadAllAsync<PublicNoticeGrant>()).Any(grant => grant.PersonId == "first"));
        Assert.AreEqual(DeliveryStatus.Excluded, (await app.Data.Store.ReadAllAsync<ReportDelivery>()).Single(row => row.PersonId == "first").Status);
        Assert.AreEqual(0, app.Data.Sender.Calls);
        Assert.IsNull((await app.Data.Store.ReadAsync<CleanupBatch>(batch.Id))!.DeleteAfter);
    }
}
