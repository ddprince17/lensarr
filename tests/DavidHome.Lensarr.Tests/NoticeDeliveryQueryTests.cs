using System.Text.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class NoticeDeliveryQueryTests
{
    [TestMethod]
    public async Task NamesAndMissingEmailAreSearchableBeforePagingAndProgressReadsNeverSubmitOrExposeProtectedMail()
    {
        await using var fixture = new TestFixture(new ManualTimeProvider(DateTimeOffset.UtcNow));
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1, recipientCount: 13);
        var noEmail = (await fixture.Store.ReadAsync<Person>("recipient-12"))!;
        await fixture.Store.WriteAsync(noEmail with { Name = "Named recipient without email", Email = null });
        await fixture.Reports.QueueAsync(batch.Id, "administrator", default);
        var deliveries = await fixture.Store.ReadAllAsync<ReportDelivery>();
        var failed = deliveries.First(delivery => delivery.Status == DeliveryStatus.Queued) with { Status = DeliveryStatus.Failed, Error = "Correct the sender address." };
        await fixture.Store.WriteAsync(failed);
        var person = (await fixture.Store.ReadAsync<Person>(failed.PersonId))!;
        await fixture.Store.WriteAsync(person with { Name = "Élodie Current readable display" });
        var before = JsonSerializer.Serialize(await fixture.Store.ReadAllAsync<ReportDelivery>(), ModelJson.Options);
        var query = new SqliteNoticeDeliveryQueries(fixture.DatabasePath);
        var noEmailPage = await query.ReadAsync(batch.Id, new() { Search = "named recipient", PageSize = 1 }, 5, fixture.Now, default);
        Assert.AreEqual(1, noEmailPage.Items.Length);
        Assert.IsFalse(noEmailPage.HasMore);
        Assert.AreEqual("Named recipient without email", noEmailPage.Items[0].RecipientName);
        Assert.AreEqual("", noEmailPage.Items[0].Recipient);
        Assert.AreEqual(DeliveryStatus.Excluded, noEmailPage.Items[0].Status);
        Assert.AreEqual(NoticeExclusionReason.MissingEmail, noEmailPage.Items[0].ExclusionReason);
        Assert.IsFalse(noEmailPage.Items[0].CanRetry);
        Assert.AreEqual(13, noEmailPage.Summary!.Total);
        Assert.AreEqual(1, noEmailPage.Summary.Excluded);
        Assert.AreEqual(1, noEmailPage.Summary.Failed);
        Assert.AreEqual(11, noEmailPage.Summary.Queued);
        var byName = await query.ReadAsync(batch.Id, new() { Search = "current readable", PageSize = 1 }, 5, fixture.Now, default);
        Assert.AreEqual(failed.Id, byName.Items.Single().Id);
        Assert.IsTrue(byName.Items[0].CanRetry, byName.Items[0].RetryBlocker);
        var byUnicode = await query.ReadAsync(batch.Id, new() { Search = "élodie", PageSize = 1 }, 5, fixture.Now, default);
        Assert.AreEqual(failed.Id, byUnicode.Items.Single().Id);
        var byEmail = await query.ReadAsync(batch.Id, new() { Search = failed.Recipient, PageSize = 1 }, 5, fixture.Now, default);
        Assert.AreEqual(failed.Id, byEmail.Items.Single().Id);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        do
        {
            var page = await query.ReadAsync(batch.Id, new() { PageSize = 3, Cursor = cursor }, 5, fixture.Now, default);
            foreach (var row in page.Items)
            {
                Assert.IsTrue(ids.Add(row.Id));
            }
            var json = JsonSerializer.Serialize(page, ModelJson.Options);
            foreach (var privateField in new[] { "noticeContentCiphertext", "noticePreferenceFingerprint", "publicNoticeGrantId", "keepProof", "smtpClaimId", "libraryAccessRequirements" })
            {
                Assert.IsFalse(json.Contains(privateField, StringComparison.OrdinalIgnoreCase), privateField);
            }
            cursor = page.NextCursor;
        }
        while (cursor is not null);
        Assert.AreEqual(13, ids.Count);
        Assert.AreEqual(before, JsonSerializer.Serialize(await fixture.Store.ReadAllAsync<ReportDelivery>(), ModelJson.Options));
        Assert.AreEqual(0, fixture.Sender.Calls);
    }

    [TestMethod]
    public async Task CurrentPlanProgressExcludesOtherRevisionsAndExpiredOrUncertainRowsNeverAdvertiseRetry()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1);
        await fixture.Reports.QueueAsync(batch.Id, "administrator", default);
        var deliveries = await fixture.Store.ReadAllAsync<ReportDelivery>();
        var first = deliveries[0] with { Status = DeliveryStatus.Failed };
        var uncertain = deliveries[1] with { Status = DeliveryStatus.Uncertain, SmtpAttemptCount = 1 };
        await fixture.Store.WriteManyAsync([first, uncertain, first with { Id = "old-revision", BatchRevision = batch.Revision - 1, Status = DeliveryStatus.Accepted }]);
        var query = new SqliteNoticeDeliveryQueries(fixture.DatabasePath);
        var active = await query.ReadAsync(batch.Id, new(), 5, clock.Now, default);
        Assert.AreEqual(2, active.Items.Length);
        Assert.AreEqual(2, active.Summary!.Total);
        Assert.IsFalse(active.Items.Single(row => row.Id == uncertain.Id).CanRetry);
        Assert.AreEqual("acceptanceUncertain", active.Items.Single(row => row.Id == uncertain.Id).RetryBlocker);
        var waiting = batch with { Status = BatchStatus.Waiting, NoticesCompletedAt = clock.Now, DeleteAfter = clock.Now.AddDays(batch.NoticeDays) };
        await fixture.Store.WriteAsync(waiting);
        clock.Now = waiting.DeleteAfter!.Value;
        var expired = await query.ReadAsync(batch.Id, new(), 5, clock.Now, default);
        Assert.IsTrue(expired.Items.All(row => !row.CanRetry));
        Assert.AreEqual("deadlineExpired", expired.Items.Single(row => row.Id == first.Id).RetryBlocker);
        Assert.AreEqual(waiting.DeleteAfter, expired.Summary!.DeleteAfter);
        Assert.AreEqual(0, fixture.Sender.Calls);
    }
}
