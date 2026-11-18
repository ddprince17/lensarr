using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class CleanupReviewStorageTests
{
    [TestMethod]
    public async Task EveryCanonicalTypeAndUnknownTypesInvalidateWhileExactMetadataAndNoopsDoNot()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await using var connection = await OpenAsync(fixture);
        var types = typeof(Entity).Assembly.GetTypes().Where(type => type.IsSubclassOf(typeof(Entity))).Select(type => type.Name)
            .Append("FutureUnknownSafetyFact").Distinct().Order().ToArray();
        foreach (var type in types)
        {
            var before = await GenerationAsync(connection);
            var expected = type is "AuditEntry" or "CleanupExecutionReview" ? 0 : 1;
            await WriteAsync(connection, "INSERT INTO documents(type,id,json,updated_at) VALUES($type,'generation-test','{}','first')", type);
            Assert.AreEqual(before + expected, await GenerationAsync(connection), type + " insert");
            await WriteAsync(connection, "UPDATE documents SET json='{}',updated_at='second' WHERE type=$type AND id='generation-test'", type);
            Assert.AreEqual(before + expected, await GenerationAsync(connection), type + " no-op");
            await WriteAsync(connection, "UPDATE documents SET json='{\"generationTest\":true}' WHERE type=$type AND id='generation-test'", type);
            Assert.AreEqual(before + expected * 2, await GenerationAsync(connection), type + " update");
            await WriteAsync(connection, "DELETE FROM documents WHERE type=$type AND id='generation-test'", type);
            Assert.AreEqual(before + expected * 3, await GenerationAsync(connection), type + " delete");
        }
    }

    [TestMethod]
    public async Task GenerationRollsBackAndPreparationMetadataCannotInvalidateItsOwnProof()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await using var connection = await OpenAsync(fixture);
        var before = await GenerationAsync(connection);
        await using (var transaction = connection.BeginTransaction())
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "INSERT INTO documents(type,id,json,updated_at) VALUES('KeepRequest','rollback','{}','test')";
            await command.ExecuteNonQueryAsync();
            transaction.Rollback();
        }
        Assert.AreEqual(before, await GenerationAsync(connection));
        await WriteAsync(connection, "INSERT INTO cleanup_review_jobs(batch,revision,generation,status,phase,eligible_at,requested_at,deadline) VALUES('plan',1,1,'queued','queued',0,0,1)");
        await WriteAsync(connection, "UPDATE cleanup_review_jobs SET status='running',owner='worker',lease_until=2 WHERE batch='plan'");
        await WriteAsync(connection, "INSERT INTO cleanup_review_results(id,batch,revision,generation,evidence_generation,checked_at,expires_at,valid_until,provisional,manifest_hash,total_count,eligible_count) VALUES('review','plan',1,1,1,0,2,2,0,'hash',1,1)");
        await WriteAsync(connection, "INSERT INTO cleanup_review_items(review,position,item_key,json) VALUES('review',0,'item','{}')");
        await WriteAsync(connection, "INSERT INTO cleanup_review_actions(review,item_position,position,json) VALUES('review',0,0,'{}')");
        await WriteAsync(connection, "INSERT INTO cleanup_review_files(review,item_position,action_position,position,json) VALUES('review',0,0,0,'{}')");
        await WriteAsync(connection, "UPDATE cleanup_review_results SET consumed_at=1 WHERE id='review'");
        Assert.AreEqual(before, await GenerationAsync(connection));
    }

    [TestMethod]
    public async Task ClaimsAndCompletionCompareGenerationOwnerAndLeaseWithoutReplacingNewerWork()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await using var first = await OpenAsync(fixture);
        await using var second = await OpenAsync(fixture);
        await WriteAsync(first, "INSERT INTO cleanup_review_jobs(batch,revision,generation,status,phase,eligible_at,requested_at,deadline) VALUES('plan',1,1,'queued','queued',0,0,10)");
        const string claim = "UPDATE cleanup_review_jobs SET status='running',owner=$type,lease_until=5,attempts=attempts+1 WHERE batch='plan' AND generation=1 AND status='queued'";
        Assert.AreEqual(1, await WriteAsync(first, claim, "first"));
        Assert.AreEqual(0, await WriteAsync(second, claim, "second"));
        await WriteAsync(second, "UPDATE cleanup_review_jobs SET revision=2,generation=2,status='queued',owner=NULL,lease_until=NULL WHERE batch='plan'");
        Assert.AreEqual(0, await WriteAsync(first, "UPDATE cleanup_review_jobs SET status='current' WHERE batch='plan' AND revision=1 AND generation=1 AND owner='first' AND lease_until>0"));
        Assert.AreEqual(1, await WriteAsync(second, "UPDATE cleanup_review_jobs SET status='running',owner='second',lease_until=5 WHERE batch='plan' AND generation=2 AND status='queued'"));
        Assert.AreEqual(1, await WriteAsync(first, "UPDATE cleanup_review_jobs SET status='queued',owner=NULL,lease_until=NULL WHERE status='running' AND lease_until<=5"));
        Assert.AreEqual(0, await WriteAsync(second, "UPDATE cleanup_review_jobs SET status='current' WHERE batch='plan' AND generation=2 AND owner='second' AND lease_until>5"));
    }

    private static async Task<SqliteConnection> OpenAsync(TestFixture fixture)
    {
        var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        return connection;
    }

    private static async Task<long> GenerationAsync(SqliteConnection connection)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT generation FROM cleanup_review_evidence WHERE id=1";
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<int> WriteAsync(SqliteConnection connection, string sql, string type = "unused")
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("$type", type);
        return await command.ExecuteNonQueryAsync();
    }
}
