using System.Globalization;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>Consumes immutable review metadata without loading action, file or membership rows in HTTP.</summary>
internal static class ReportingCleanupReviewConfirmation
{
    internal static async Task ConsumeAsync(SqliteConnection connection, SqliteTransaction transaction, string batchId,
        string reviewId, string actor, DateTimeOffset now, TimeProvider clock, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(reviewId) || reviewId.Length > 256)
        {
            throw Changed();
        }
        await using var command = ReportingDb.Command(connection, transaction, """
            SELECT r.revision,r.generation,r.evidence_generation,r.expires_at,r.valid_until,r.consumed_at,r.provisional,
              r.eligible_count,r.manifest_hash,j.revision,j.generation,j.status,json_extract(d.json,'$.revision'),
              json_extract(d.json,'$.status'),json_extract(d.json,'$.deleteAfter'),json_extract(d.json,'$.noticesCompletedAt'),
              json_extract(d.json,'$.cancellationRequestedAt'),json_extract(d.json,'$.executionConfirmedAt'),
              EXISTS(SELECT 1 FROM documents c WHERE c.type='CleanupCancellation' AND c.id=d.id
                AND json_extract(c.json,'$.revision')=json_extract(d.json,'$.revision')),
              (SELECT generation FROM cleanup_review_evidence WHERE id=1),
              coalesce((SELECT ready FROM cleanup_plan_index WHERE id=1 AND version=1),0)
            FROM cleanup_review_results r JOIN documents d ON d.type='CleanupBatch' AND d.id=r.batch
              LEFT JOIN cleanup_review_jobs j ON j.batch=r.batch
            WHERE r.id=$id AND r.batch=$batch
            """, ("$id", reviewId), ("$batch", batchId));
        int revision;
        DateTimeOffset expires;
        DateTimeOffset validUntil;
        DateTimeOffset deadline;
        var current = CurrentTime(clock, now);
        await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(ct).ConfigureAwait(false) || !reader.IsDBNull(5) || reader.GetBoolean(6) || reader.GetInt32(7) < 1 ||
                string.IsNullOrWhiteSpace(reader.GetString(8)) || reader.IsDBNull(9) || reader.GetInt32(0) != reader.GetInt32(9) ||
                reader.GetInt64(1) != reader.GetInt64(10) || reader.GetString(11) != "current" || reader.GetInt32(0) != reader.GetInt32(12) ||
                reader.GetString(13) != "ready" || reader.IsDBNull(14) || reader.IsDBNull(15) || !reader.IsDBNull(16) || !reader.IsDBNull(17) ||
                reader.GetBoolean(18) || reader.GetInt64(2) != reader.GetInt64(19) || !reader.GetBoolean(20))
            {
                throw Changed();
            }
            revision = reader.GetInt32(0);
            expires = ReportingDb.Date(reader[3])!.Value;
            validUntil = ReportingDb.Date(reader[4])!.Value;
            deadline = DateTimeOffset.Parse(reader.GetString(14), CultureInfo.InvariantCulture);
            if (expires <= current || validUntil <= current || deadline > current)
            {
                throw Changed();
            }
        }
        await using var consume = ReportingDb.Command(connection, transaction,
            "UPDATE cleanup_review_results SET consumed_at=$now WHERE id=$id AND consumed_at IS NULL",
            ("$id", reviewId), ("$now", ReportingDb.Date(current)));
        if (await consume.ExecuteNonQueryAsync(ct).ConfigureAwait(false) != 1)
        {
            throw Changed();
        }
        await using var queue = ReportingDb.Command(connection, transaction, """
            UPDATE documents SET json=json_set(json,'$.status','queued','$.executionReviewId',$id,
              '$.executionConfirmedAt',$at,'$.executionConfirmedBy',$actor),updated_at=$at
            WHERE type='CleanupBatch' AND id=$batch AND json_extract(json,'$.revision')=$revision
              AND json_extract(json,'$.status')='ready' AND json_extract(json,'$.executionConfirmedAt') IS NULL
              AND json_extract(json,'$.cancellationRequestedAt') IS NULL
            """, ("$id", reviewId), ("$at", current.ToString("O")), ("$actor", actor), ("$batch", batchId), ("$revision", revision));
        if (await queue.ExecuteNonQueryAsync(ct).ConfigureAwait(false) != 1)
        {
            throw Changed();
        }
        // Match the canonical batch-write revocation side effect without materializing its target JSON.
        await ReportingDb.ExecuteAsync(connection, transaction,
            "UPDATE public_notice_grants SET revoked=1 WHERE batch=$batch AND revoked=0", ct, ("$batch", batchId)).ConfigureAwait(false);
        await SqliteReportingStore.WriteDocumentAsync(connection, transaction, ModelJson.Change(new AuditEntry
        {
            At = current,
            Actor = actor,
            Action = "batch.execution.confirmed",
            Detail = batchId
        }), ct).ConfigureAwait(false);
        current = CurrentTime(clock, now);
        if (expires <= current || validUntil <= current || deadline > current)
        {
            throw Changed();
        }
        ct.ThrowIfCancellationRequested();
    }

    internal static async Task ReleaseAsync(SqliteConnection connection, SqliteTransaction transaction, string batchId,
        string reviewId, DateTimeOffset now, CancellationToken ct)
    {
        await ReportingDb.ExecuteAsync(connection, transaction, """
            UPDATE documents SET json=json_set(json,'$.status','ready','$.executionReviewId',NULL,
              '$.executionConfirmedAt',NULL,'$.executionConfirmedBy',NULL,
              '$.workflowMessage','Execution could not start. Check the latest error, then refresh the review and confirm again. No provider changes were attempted.'),updated_at=$at
            WHERE type='CleanupBatch' AND id=$batch AND json_extract(json,'$.status')='queued'
              AND json_extract(json,'$.executionReviewId')=$id
              AND EXISTS(SELECT 1 FROM cleanup_review_results r WHERE r.id=$id AND r.batch=$batch AND r.consumed_at IS NOT NULL)
            """, ct, ("$batch", batchId), ("$id", reviewId), ("$at", now.ToString("O"))).ConfigureAwait(false);
    }

    private static DateTimeOffset CurrentTime(TimeProvider clock, DateTimeOffset provided)
    {
        var current = clock.GetUtcNow();
        return current > provided ? current : provided;
    }

    private static ReportingException Changed() => new("This final review changed, expired or was already confirmed. Refresh checks and review the current plan again.", 409);
}
