using System.Text.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class NoticeAcknowledgementQueueRaceTests
{
    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task NewClaimOrCapabilityAfterApprovalRejectsStaleConsumptionAtomically(bool claim)
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1);
        var person = (await fixture.Store.ReadAsync<Person>("first"))!;
        await fixture.Store.WriteAsync(person with { LibraryAccessInvalidatedAt = clock.Now });
        clock.Now = clock.Now.AddSeconds(1);
        var resolutions = new SqliteNoticeRecipientResolutions(fixture.DatabasePath, clock);
        var review = await resolutions.ReviewAsync(batch.Id, "first", default);
        await resolutions.ApproveAsync(batch.Id, "first", review.Revision, review.Fingerprint, "admin", default);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var anotherProcess = new NoticeQueueProcess(fixture, new FakeReportRenderer
        {
            BeforeRender = () =>
            {
                entered.TrySetResult();
                return release.Task;
            }
        });
        Assert.AreNotSame(fixture.Store, anotherProcess.Store);
        var queue = anotherProcess.Reports.QueueAsync(batch.Id, "other-admin", default);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (claim)
            {
                await fixture.Store.WriteAsync(new AuditEntry
                {
                    At = clock.Now,
                    Actor = "notice-worker",
                    Action = "notice.smtp.claimed",
                    Detail = JsonSerializer.Serialize(new { BatchId = batch.Id, PersonId = "first", DeliveryId = "independent-process-claim" }, ModelJson.Options)
                });
            }
            else
            {
                await fixture.Store.WriteAsync(new PublicNoticeGrant
                {
                    Id = new string('d', 64),
                    BatchId = batch.Id,
                    Revision = batch.Revision,
                    PersonId = "first",
                    NoticesStartedAt = batch.NoticesStartedAt!.Value,
                    NoticeDays = batch.NoticeDays
                });
            }
            var existingGrants = (await fixture.Store.ReadAllAsync<PublicNoticeGrant>()).Select(ModelJson.Change).ToArray();
            release.TrySetResult();
            var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => queue);
            Assert.AreEqual(409, error.StatusCode);
            Assert.AreEqual(NoticePreparationReason.HistoryPresent, error.NoticePreparation!.Reason);
            Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<ReportDelivery>()).Length);
            CollectionAssert.AreEqual(existingGrants, (await fixture.Store.ReadAllAsync<PublicNoticeGrant>()).Select(ModelJson.Change).ToArray());
            Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<PublicNoticeItem>()).Length);
            Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<NoticeRecipientAcknowledgement>()).Length);
            Assert.IsFalse((await fixture.Store.ReadAllAsync<AuditEntry>()).Any(audit => audit.Action == "reports.queued"));
            Assert.AreEqual(0, fixture.Sender.Calls);
        }
        finally
        {
            release.TrySetResult();
        }
    }
}
