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
        var requested = await store.RequestAsync(batch.Id, batch.Revision, null, false, fixture.Now, default);
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO cleanup_review_results(id,batch,revision,generation,evidence_generation,checked_at,expires_at,valid_until,
              provisional,manifest_hash,total_count,eligible_count)
            SELECT 'review',$batch,$revision,$generation,generation,$now,$expires,$valid,0,'synthetic-manifest',25,20 FROM cleanup_review_evidence WHERE id=1;
            UPDATE cleanup_review_jobs SET status='current' WHERE batch=$batch;
            """;
        command.Parameters.AddWithValue("$batch", batch.Id);
        command.Parameters.AddWithValue("$revision", batch.Revision);
        command.Parameters.AddWithValue("$generation", requested.RequestedGeneration);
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
        var refresh = await store.RequestAsync(batch.Id, batch.Revision, requested.RequestedGeneration, true, fixture.Now, default);
        Assert.AreEqual(requested.RequestedGeneration + 1, refresh.RequestedGeneration);
        Assert.AreEqual(requested.RequestedGeneration, refresh.CompletedGeneration);
        Assert.IsTrue(refresh.Stale);
        Assert.IsFalse(refresh.CanConfirm);
        Assert.AreEqual("review", refresh.ReviewId);
    }

    [TestMethod]
    public async Task CoherentCapturePreservesBindingsAndRejectsCurrentPrivacyChanges()
    {
        await using var fixture = new TestFixture();
        var batch = await WaitingAsync(fixture);
        var store = new SqliteCleanupReviewStore(fixture.DatabasePath);
        await store.RequestAsync(batch.Id, batch.Revision, null, false, fixture.Now, default);
        var job = (await store.TryClaimAsync("worker", fixture.Now, fixture.Now.AddMinutes(2), default))!;
        var captured = (await store.CaptureAsync(job, fixture.Now, default))!;
        Assert.AreEqual(batch.Id, captured.Batch.Id);
        Assert.AreEqual(batch.Targets.Count, captured.Candidates.Length);
        Assert.AreEqual(fixture.Now.AddMinutes(15), captured.ValidUntil);
        var person = (await fixture.Store.ReadAsync<Person>("first"))!;
        await fixture.Store.WriteAsync(person with { LibraryAccessInvalidatedAt = batch.NoticesStartedAt });
        Assert.AreEqual(409, (await Assert.ThrowsExceptionAsync<ReportingException>(() => store.CaptureAsync(job, fixture.Now, default))).StatusCode);
    }

    [TestMethod]
    public async Task CoherentCaptureBoundsProtectionHealthAndPolicyClockTransitions()
    {
        await using var fixture = new TestFixture();
        var batch = await WaitingAsync(fixture);
        var store = new SqliteCleanupReviewStore(fixture.DatabasePath);
        await store.RequestAsync(batch.Id, batch.Revision, null, false, fixture.Now, default);
        var job = (await store.TryClaimAsync("worker", fixture.Now, fixture.Now.AddMinutes(2), default))!;
        await fixture.Store.WriteAsync(new Protection { Id = "temporary", ItemKey = batch.Targets[0].ItemKey, ExpiresAt = fixture.Now.AddSeconds(30) });
        var server = (await fixture.Store.ReadAsync<Connection>("plex"))!;
        await fixture.Store.WriteAsync(server with { LastSuccessfulSync = fixture.Now.AddMinutes(-120).AddSeconds(45) });
        var protection = (await store.CaptureAsync(job, fixture.Now, default))!;
        Assert.IsTrue(protection.ValidUntil <= fixture.Now.AddSeconds(30) && protection.ValidUntil >= fixture.Now.AddSeconds(30).AddMilliseconds(-2));
        var source = (await fixture.Store.ReadAsync<SourceItem>(batch.Targets[0].SourceItemIds[0]))!;
        await fixture.Store.WriteAsync(source with { SourceAddedAt = fixture.Now.AddDays(-batch.Policy.MinimumAgeDays).AddSeconds(20) });
        var policy = (await store.CaptureAsync(job, fixture.Now, default))!;
        Assert.IsTrue(policy.ValidUntil <= fixture.Now.AddSeconds(20) && policy.ValidUntil >= fixture.Now.AddSeconds(20).AddMilliseconds(-2));
        Assert.IsTrue(policy.Generation > protection.Generation);
    }

    [TestMethod]
    public async Task WaitingTransitionSchedulesFourHoursBeforeUnchangedDeadlineAndSurvivesStoreRestart()
    {
        await using var fixture = new TestFixture();
        var batch = await WaitingAsync(fixture);
        var store = new SqliteCleanupReviewStore(fixture.DatabasePath);
        var scheduled = await store.StatusAsync(batch.Id, fixture.Now, default);
        Assert.AreEqual("scheduled", scheduled.Status);
        Assert.AreEqual(1L, scheduled.RequestedGeneration);
        Assert.IsTrue(Math.Abs((scheduled.EligibleAt!.Value - batch.DeleteAfter!.Value.AddHours(-4)).TotalMilliseconds) <= 1);
        await fixture.Store.WriteAsync(batch with { WorkflowMessage = "Unchanged deadline" });
        var restarted = new SqliteCleanupReviewStore(fixture.DatabasePath);
        Assert.AreEqual(1L, (await restarted.StatusAsync(batch.Id, fixture.Now, default)).RequestedGeneration);
        Assert.IsNull(await restarted.TryClaimAsync("early", scheduled.EligibleAt.Value.AddSeconds(-1), scheduled.EligibleAt.Value.AddMinutes(1), default));
        var due = await restarted.TryClaimAsync("due", scheduled.EligibleAt.Value.AddSeconds(1), scheduled.EligibleAt.Value.AddMinutes(1), default);
        Assert.IsNotNull(due);
        Assert.AreEqual(batch.DeleteAfter.Value, due.Deadline);
        Assert.AreEqual(batch.DeleteAfter, (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.DeleteAfter);
        Assert.IsFalse((await restarted.StatusAsync(batch.Id, fixture.Now, default)).CanConfirm);
    }

    [TestMethod]
    public async Task ShortRemainingWaitIsDueOnceAndNeverExtendsTheDeadline()
    {
        await using var fixture = new TestFixture();
        var batch = await WaitingAsync(fixture);
        batch = batch with { NoticesCompletedAt = fixture.Now.AddDays(-batch.NoticeDays).AddHours(1), DeleteAfter = fixture.Now.AddHours(1) };
        await fixture.Store.WriteAsync(batch);
        var store = new SqliteCleanupReviewStore(fixture.DatabasePath);
        var job = await store.TryClaimAsync("worker", fixture.Now, fixture.Now.AddMinutes(1), default);
        Assert.IsNotNull(job);
        Assert.IsNull(await store.TryClaimAsync("duplicate", fixture.Now, fixture.Now.AddMinutes(1), default));
        Assert.AreEqual(batch.DeleteAfter, (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.DeleteAfter);
        Assert.IsFalse((await store.StatusAsync(batch.Id, fixture.Now, default)).CanConfirm);
    }

    [TestMethod]
    public async Task ExpiredWorkerLeaseRequestsReuseGenerationUntilWorkerReclaimsIt()
    {
        await using var fixture = new TestFixture();
        var batch = await WaitingAsync(fixture);
        var store = new SqliteCleanupReviewStore(fixture.DatabasePath);
        await store.RequestAsync(batch.Id, batch.Revision, 0, true, fixture.Now, default);
        var job = (await store.TryClaimAsync("original", fixture.Now, fixture.Now.AddMinutes(1), default))!;
        var later = fixture.Now.AddMinutes(2);
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await using var metadata = connection.CreateCommand();
        metadata.CommandText = "SELECT generation||'|'||status||'|'||phase||'|'||eligible_at||'|'||requested_at||'|'||owner||'|'||lease_until||'|'||attempts FROM cleanup_review_jobs WHERE batch=$batch";
        metadata.Parameters.AddWithValue("$batch", batch.Id);
        var before = await metadata.ExecuteScalarAsync();
        var requests = await Task.WhenAll(Enumerable.Range(0, 8).Select(index => Task.Run(() =>
            new SqliteCleanupReviewStore(fixture.DatabasePath).RequestAsync(batch.Id, batch.Revision,
                job.Generation, index % 2 == 0, later, default))));
        Assert.IsTrue(requests.All(status => status.RequestedGeneration == job.Generation && status.Status == "running"));
        Assert.AreEqual(before, await metadata.ExecuteScalarAsync(), "Duplicate requests must not touch the durable job.");
        var reclaimed = (await store.TryClaimAsync("replacement", later, later.AddMinutes(1), default))!;
        Assert.AreEqual(job.Generation, reclaimed.Generation);
        Assert.AreEqual(2, reclaimed.Attempts);
        Assert.IsFalse(await store.RenewAsync(job, later, later.AddMinutes(1), default));
    }

    [TestMethod]
    public async Task ReopeningExpiredCompletedReviewReusesSnapshotWithoutRequestingWork()
    {
        await using var fixture = new TestFixture();
        var (store, job, evidence, review) = await CleanupReviewResultsTests.PrepareAsync(fixture);
        Assert.IsTrue(await store.CompleteAsync(job, evidence, review, fixture.Now, default));
        var fresh = await store.RequestAsync(job.BatchId, job.Revision, job.Generation, false, fixture.Now, default);
        Assert.AreEqual(job.Generation, fresh.RequestedGeneration);
        Assert.IsTrue(fresh.CanConfirm);
        Assert.IsNull(await store.TryClaimAsync("fresh-reopen", fixture.Now, fixture.Now.AddMinutes(1), default));
        var later = fixture.Now.AddDays(1);
        var opened = await store.RequestAsync(job.BatchId, job.Revision, job.Generation, false, later, default);
        Assert.AreEqual(job.Generation, opened.RequestedGeneration);
        Assert.AreEqual(review.Id, opened.ReviewId);
        Assert.AreEqual("stale", opened.Status);
        Assert.IsFalse(opened.CanConfirm);
        Assert.IsNull(await store.TryClaimAsync("must-not-run", later, later.AddMinutes(1), default));
        var refreshed = await store.RequestAsync(job.BatchId, job.Revision, job.Generation, true, later, default);
        Assert.AreEqual(job.Generation + 1, refreshed.RequestedGeneration);
        Assert.AreEqual(review.Id, refreshed.ReviewId);
        Assert.IsFalse(refreshed.CanConfirm);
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
