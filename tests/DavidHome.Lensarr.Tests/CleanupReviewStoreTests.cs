using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class CleanupReviewStoreTests
{
    [TestMethod]
    public async Task ConcurrentRequestsDeduplicateAndOnlyOneUnexpiredClaimCanRenew()
    {
        await using var fixture = new TestFixture();
        var batch = await WaitingAsync(fixture);
        var first = new SqliteCleanupReviewStore(fixture.DatabasePath);
        var second = new SqliteCleanupReviewStore(fixture.DatabasePath);
        var requested = await Task.WhenAll(Task.Run(() => first.RequestAsync(batch.Id, batch.Revision, 0, true, fixture.Now, default)),
            Task.Run(() => second.RequestAsync(batch.Id, batch.Revision, 0, true, fixture.Now, default)));
        Assert.IsTrue(requested.All(status => status.RequestedGeneration == 1 && status.Status == "queued" && !status.CanConfirm));
        var job = (await first.TryClaimAsync("first", fixture.Now, fixture.Now.AddMinutes(1), default))!;
        Assert.IsNull(await second.TryClaimAsync("second", fixture.Now, fixture.Now.AddMinutes(1), default));
        Assert.IsTrue(await first.RenewAsync(job, fixture.Now, fixture.Now.AddMinutes(2), default));
        var replacement = (await second.TryClaimAsync("second", fixture.Now.AddMinutes(3), fixture.Now.AddMinutes(4), default))!;
        Assert.AreEqual(job.Generation, replacement.Generation);
        Assert.AreEqual(2, replacement.Attempts);
        Assert.IsFalse(await first.RenewAsync(job, fixture.Now.AddMinutes(3), fixture.Now.AddMinutes(4), default));
        Assert.IsTrue(await second.RenewAsync(replacement, fixture.Now.AddMinutes(3), fixture.Now.AddMinutes(5), default));
    }

    [DataTestMethod]
    [DataRow("revision")]
    [DataRow("deadline")]
    [DataRow("cancel")]
    public async Task ChangedCanonicalPlanCannotBeClaimedOrRenewed(string change)
    {
        await using var fixture = new TestFixture();
        var batch = await WaitingAsync(fixture);
        var store = new SqliteCleanupReviewStore(fixture.DatabasePath);
        await store.RequestAsync(batch.Id, batch.Revision, null, false, fixture.Now, default);
        var job = (await store.TryClaimAsync("worker", fixture.Now, fixture.Now.AddMinutes(1), default))!;
        if (change == "revision")
        {
            await fixture.Store.WriteAsync(batch with { Revision = batch.Revision + 1 });
        }
        else if (change == "deadline")
        {
            await fixture.Store.WriteAsync(batch with { DeleteAfter = batch.DeleteAfter!.Value.AddHours(1) });
        }
        else
        {
            await fixture.Workflow.CancelAsync(batch.Id, "admin", default);
        }
        Assert.IsFalse(await store.RenewAsync(job, fixture.Now, fixture.Now.AddMinutes(2), default));
        Assert.IsNull(await store.TryClaimAsync("replacement", fixture.Now.AddMinutes(3), fixture.Now.AddMinutes(4), default));
        Assert.IsFalse((await store.StatusAsync(batch.Id, fixture.Now, default)).CanConfirm);
        if (change != "cancel")
        {
            var revision = change == "revision" ? batch.Revision + 1 : batch.Revision;
            var next = await store.RequestAsync(batch.Id, revision, 1, true, fixture.Now, default);
            Assert.AreEqual(2L, next.RequestedGeneration);
            Assert.AreEqual("queued", next.Status);
        }
    }

    [TestMethod]
    public async Task ClockExpiryAndRefreshRetainDisplayMetadataWithoutAuthority()
    {
        await using var fixture = new TestFixture();
        var batch = await WaitingAsync(fixture);
        batch = batch with { Status = BatchStatus.Ready, NoticesCompletedAt = fixture.Now.AddDays(-3), DeleteAfter = fixture.Now.AddDays(-1) };
        await fixture.Store.WriteAsync(batch);
        var store = new SqliteCleanupReviewStore(fixture.DatabasePath);
        await store.RequestAsync(batch.Id, batch.Revision, null, false, fixture.Now, default);
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO cleanup_review_results(id,batch,revision,generation,evidence_generation,checked_at,expires_at,valid_until,
              provisional,manifest_hash,total_count,eligible_count)
            SELECT 'review',$batch,$revision,1,generation,$now,$expires,$valid,0,'synthetic-manifest',25,20 FROM cleanup_review_evidence WHERE id=1;
            UPDATE cleanup_review_jobs SET status='current' WHERE batch=$batch;
            """;
        command.Parameters.AddWithValue("$batch", batch.Id);
        command.Parameters.AddWithValue("$revision", batch.Revision);
        command.Parameters.AddWithValue("$now", ReportingDb.Date(fixture.Now));
        command.Parameters.AddWithValue("$expires", ReportingDb.Date(fixture.Now.AddMinutes(15)));
        command.Parameters.AddWithValue("$valid", ReportingDb.Date(fixture.Now.AddSeconds(30)));
        await command.ExecuteNonQueryAsync();
        var current = await store.StatusAsync(batch.Id, fixture.Now, default);
        Assert.IsTrue(current.CanConfirm);
        var expired = await store.StatusAsync(batch.Id, fixture.Now.AddSeconds(31), default);
        Assert.IsFalse(expired.CanConfirm);
        Assert.IsTrue(expired.Stale);
        Assert.AreEqual("stale", expired.Status);
        Assert.AreEqual("review", expired.ReviewId);
        Assert.AreEqual(25, expired.TotalCount);
        var refresh = await store.RequestAsync(batch.Id, batch.Revision, 1, true, fixture.Now, default);
        Assert.AreEqual(2L, refresh.RequestedGeneration);
        Assert.AreEqual(1L, refresh.CompletedGeneration);
        Assert.IsTrue(refresh.Stale);
        Assert.IsFalse(refresh.CanConfirm);
        Assert.AreEqual("review", refresh.ReviewId);
    }

    private static async Task<CleanupBatch> WaitingAsync(TestFixture fixture)
    {
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, 1, secondRecipient: false);
        batch = batch with { Status = BatchStatus.Waiting, NoticesCompletedAt = fixture.Now, DeleteAfter = fixture.Now.AddDays(batch.NoticeDays) };
        await fixture.Store.WriteAsync(batch);
        return batch;
    }
}
