using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class CleanupReviewConfirmationTests
{
    [TestMethod]
    public async Task ConfirmationReadsOnlyMetadataAndQueueFullCannotReviveTheConsumedSnapshot()
    {
        await using var fixture = new TestFixture();
        var (store, job, evidence, review) = await CleanupReviewResultsTests.PrepareAsync(fixture, files: 60);
        Assert.IsTrue(await store.CompleteAsync(job, evidence, review, fixture.Now, default));
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await ReportingDb.ConfigureAsync(connection, default);
        await using (var grant = connection.CreateCommand())
        {
            grant.CommandText = "INSERT INTO public_notice_grants(id,batch,person,revision,notices_at,days,preferences) VALUES('synthetic-grant',$batch,'synthetic-person',1,'captured',0,'synthetic-preferences')";
            grant.Parameters.AddWithValue("$batch", job.BatchId);
            await grant.ExecuteNonQueryAsync();
        }
        await using (var transaction = connection.BeginTransaction())
        {
            using var guard = new TvQueryObservation(connection, reviewMetadataOnly: true);
            await ReportingCleanupReviewConfirmation.ConsumeAsync(connection, transaction, job.BatchId, review.Id, "admin", fixture.Now, fixture.Clock, default);
            Assert.IsTrue(guard.VmSteps > 0);
            transaction.Commit();
        }
        var queued = (await fixture.Store.ReadAsync<CleanupBatch>(job.BatchId))!;
        Assert.AreEqual(BatchStatus.Queued, queued.Status);
        Assert.AreEqual(0, queued.Targets.Sum(target => target.Actions.Count));
        Assert.AreEqual(review.Id, queued.ExecutionReviewId);
        Assert.IsNotNull((await store.ManifestAsync(job.BatchId, review.Id, job.Revision, true, default)).ConsumedAt);
        Assert.AreEqual(409, (await Assert.ThrowsExceptionAsync<ReportingException>(() => store.ConsumeAsync(job.BatchId, review.Id, "admin", fixture.Now, default))).StatusCode);
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "batch.execution.confirmed"));
        await store.ReleaseAsync(job.BatchId, review.Id, fixture.Now, default);
        Assert.AreEqual(BatchStatus.Ready, (await fixture.Store.ReadAsync<CleanupBatch>(job.BatchId))!.Status);
        Assert.AreEqual(409, (await Assert.ThrowsExceptionAsync<ReportingException>(() => store.ConsumeAsync(job.BatchId, review.Id, "admin", fixture.Now, default))).StatusCode);
        await using var revoked = connection.CreateCommand();
        revoked.CommandText = "SELECT revoked FROM public_notice_grants WHERE id='synthetic-grant'";
        Assert.AreEqual(1L, (long)(await revoked.ExecuteScalarAsync())!);
        Assert.AreEqual(0, fixture.Plex.Deletes);
    }

    [DataTestMethod]
    [DataRow("revision")]
    [DataRow("keep")]
    [DataRow("file")]
    [DataRow("expiry")]
    [DataRow("refresh")]
    [DataRow("cancel")]
    [DataRow("legacy")]
    [DataRow("provisional")]
    public async Task ChangedOrUnpreparedFactsCannotAuthorizeAQueue(string change)
    {
        await using var fixture = new TestFixture();
        var (store, job, evidence, review) = await CleanupReviewResultsTests.PrepareAsync(fixture, ready: change != "provisional");
        Assert.IsTrue(await store.CompleteAsync(job, evidence, review, fixture.Now, default));
        var now = fixture.Now;
        var id = review.Id;
        if (change == "revision")
        {
            await fixture.Store.WriteAsync(evidence.Batch with { Revision = evidence.Batch.Revision + 1 });
        }
        else if (change == "keep")
        {
            await fixture.Store.WriteAsync(new KeepRequest { Id = "new-keep", ItemKey = review.Items[0].ItemKey });
        }
        else if (change == "file")
        {
            var source = (await fixture.Store.ReadAsync<SourceItem>(evidence.Batch.Targets[0].SourceItemIds[0]))!;
            await fixture.Store.WriteAsync(source with { Files = [new("/movies/changed.mkv", 1000)] });
        }
        else if (change == "expiry")
        {
            now = evidence.ValidUntil.AddSeconds(1);
        }
        else if (change == "refresh")
        {
            await store.RequestAsync(job.BatchId, job.Revision, job.Generation, true, fixture.Now, default);
        }
        else if (change == "cancel")
        {
            await fixture.Workflow.CancelAsync(job.BatchId, "admin", default);
        }
        else if (change == "legacy")
        {
            var legacy = review with { Id = "legacy-document-review", ConsumedAt = null };
            await fixture.Store.WriteAsync(legacy);
            id = legacy.Id;
        }
        Assert.AreEqual(409, (await Assert.ThrowsExceptionAsync<ReportingException>(() => store.ConsumeAsync(job.BatchId, id, "admin", now, default))).StatusCode);
        Assert.AreNotEqual(BatchStatus.Queued, (await fixture.Store.ReadAsync<CleanupBatch>(job.BatchId))!.Status);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "batch.execution.confirmed"));
    }

    [TestMethod]
    public async Task ClockExpiryAtConfirmationCommitRollsBackEveryAuthorizationWrite()
    {
        var clock = new RetryCommitTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        var (store, job, evidence, review) = await CleanupReviewResultsTests.PrepareAsync(fixture);
        evidence = evidence with { ValidUntil = fixture.Now.AddSeconds(30) };
        Assert.IsTrue(await store.CompleteAsync(job, evidence, review, fixture.Now, default));
        clock.ExpireOnSecondRead(evidence.ValidUntil);
        Assert.AreEqual(409, (await Assert.ThrowsExceptionAsync<ReportingException>(() => store.ConsumeAsync(job.BatchId, review.Id, "admin", fixture.Now, default))).StatusCode);
        Assert.AreEqual(BatchStatus.Ready, (await fixture.Store.ReadAsync<CleanupBatch>(job.BatchId))!.Status);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "batch.execution.confirmed"));
        Assert.AreEqual(409, (await Assert.ThrowsExceptionAsync<ReportingException>(() => store.ManifestAsync(job.BatchId, review.Id, job.Revision, true, default))).StatusCode);
    }
}
