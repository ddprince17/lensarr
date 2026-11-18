using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>Dedicated indexed preparation claims and metadata-only status reads without provider I/O.</summary>
/// <param name="path">The initialized canonical database.</param>
public sealed class SqliteCleanupReviewStore(string path) : ICleanupReviewStore
{
    /// <inheritdoc />
    public async Task<CleanupReviewStatus> RequestAsync(string batchId, int expectedRevision, long? lastSeenGeneration,
        bool refresh, DateTimeOffset now, CancellationToken ct)
    {
        if (expectedRevision < 0 || lastSeenGeneration < 0)
        {
            throw new ReportingException("Review the current plan revision and preparation generation.");
        }
        await using var connection = await OpenAsync(false, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        var current = await StatusAsync(connection, transaction, batchId, now, ct).ConfigureAwait(false);
        if (current.BatchRevision != expectedRevision)
        {
            throw new ReportingException("This plan changed. Refresh the plan before preparing another review.", 409);
        }
        if (current.Status == "cancelled")
        {
            throw new ReportingException("This plan is no longer available for final review.", 409);
        }
        await using var eligible = ReportingDb.Command(connection, transaction, """
            SELECT EXISTS(SELECT 1 FROM documents WHERE type='CleanupBatch' AND id=$batch
              AND json_extract(json,'$.status') IN ('waiting','ready')
              AND json_extract(json,'$.noticesCompletedAt') IS NOT NULL
              AND json_extract(json,'$.deleteAfter') IS NOT NULL
              AND json_extract(json,'$.executionConfirmedAt') IS NULL)
            """, ("$batch", batchId));
        if (Convert.ToInt32(await eligible.ExecuteScalarAsync(ct).ConfigureAwait(false)) != 1)
        {
            throw new ReportingException("Complete notices before preparing final review checks.", 409);
        }
        await using var inflight = ReportingDb.Command(connection, transaction, """
            SELECT EXISTS(SELECT 1 FROM cleanup_review_jobs WHERE batch=$batch AND revision=$revision
              AND (status='queued' OR status='running' AND lease_until>$now))
            """, ("$batch", batchId), ("$revision", expectedRevision), ("$now", ReportingDb.Date(now)));
        var busy = Convert.ToInt32(await inflight.ExecuteScalarAsync(ct).ConfigureAwait(false)) == 1;
        if (busy || !refresh && (current.CanConfirm || current.Status == "scheduled" && current.CompletedGeneration is not null && current.EligibleAt > now) || lastSeenGeneration is { } seen && current.RequestedGeneration > seen && current.CanConfirm)
        {
            return current;
        }
        await ReportingDb.ExecuteAsync(connection, transaction, """
            INSERT INTO cleanup_review_jobs(batch,revision,generation,status,phase,eligible_at,requested_at,deadline)
            SELECT id,$revision,1,'queued','queued',$now,$now,julianday(json_extract(json,'$.deleteAfter'))
            FROM documents WHERE type='CleanupBatch' AND id=$batch
            ON CONFLICT(batch) DO UPDATE SET revision=excluded.revision,generation=cleanup_review_jobs.generation+1,
              status='queued',phase='queued',eligible_at=excluded.eligible_at,requested_at=excluded.requested_at,
              deadline=excluded.deadline,owner=NULL,lease_until=NULL,attempts=0,error=NULL
            """, ct, ("$batch", batchId), ("$revision", expectedRevision), ("$now", ReportingDb.Date(now))).ConfigureAwait(false);
        var result = await StatusAsync(connection, transaction, batchId, now, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        transaction.Commit();
        return result;
    }

    /// <inheritdoc />
    public async Task<CleanupReviewStatus> StatusAsync(string batchId, DateTimeOffset now, CancellationToken ct)
    {
        await using var connection = await OpenAsync(true, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        return await StatusAsync(connection, transaction, batchId, now, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<CleanupReviewJob?> TryClaimAsync(string owner, DateTimeOffset now, DateTimeOffset leaseUntil, CancellationToken ct)
    {
        ValidateLease(owner, now, leaseUntil);
        await using var connection = await OpenAsync(false, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        await using var command = ReportingDb.Command(connection, transaction, """
            SELECT batch,revision,generation,attempts,deadline FROM cleanup_review_jobs
            WHERE batch IN (
              SELECT batch FROM (SELECT batch FROM cleanup_review_jobs
                WHERE status IN ('queued','scheduled') AND eligible_at<=$now ORDER BY eligible_at,batch LIMIT 1)
              UNION ALL SELECT batch FROM (SELECT batch FROM cleanup_review_jobs
                WHERE status='running' AND lease_until<=$now ORDER BY lease_until,batch LIMIT 1))
            ORDER BY eligible_at,batch LIMIT 1
            """, ("$now", ReportingDb.Date(now)));
        CleanupReviewJob? job;
        await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            job = await reader.ReadAsync(ct).ConfigureAwait(false)
                ? new(reader.GetString(0), reader.GetInt32(1), reader.GetInt64(2), owner, leaseUntil,
                    reader.GetInt32(3) + 1, ReportingDb.Date(reader[4])!.Value) : null;
        }
        if (job is null)
        {
            return null;
        }
        await using var canonical = ReportingDb.Command(connection, transaction, """
            SELECT EXISTS(SELECT 1 FROM documents d WHERE d.type='CleanupBatch' AND d.id=$batch
              AND json_extract(d.json,'$.revision')=$revision AND json_extract(d.json,'$.status') IN ('waiting','ready')
              AND julianday(json_extract(d.json,'$.deleteAfter'))=$deadline
              AND json_extract(d.json,'$.cancellationRequestedAt') IS NULL
              AND NOT EXISTS(SELECT 1 FROM documents c WHERE c.type='CleanupCancellation' AND c.id=d.id
                AND json_extract(c.json,'$.revision')=$revision))
            """, ("$batch", job.BatchId), ("$revision", job.Revision), ("$deadline", ReportingDb.Date(job.Deadline)));
        var valid = Convert.ToInt32(await canonical.ExecuteScalarAsync(ct).ConfigureAwait(false)) == 1;
        if (!valid || job.Attempts > 3)
        {
            await ReportingDb.ExecuteAsync(connection, transaction,
                "UPDATE cleanup_review_jobs SET status=$status,phase=$phase,owner=NULL,lease_until=NULL WHERE batch=$batch AND generation=$generation", ct,
                ("$status", valid ? "failed" : "cancelled"), ("$phase", valid ? "interrupted" : "planChanged"),
                ("$batch", job.BatchId), ("$generation", job.Generation)).ConfigureAwait(false);
            transaction.Commit();
            return null;
        }
        await ReportingDb.ExecuteAsync(connection, transaction, """
            UPDATE cleanup_review_jobs SET status='running',phase='checking',owner=$owner,lease_until=$until,attempts=$attempts
            WHERE batch=$batch AND revision=$revision AND generation=$generation
            """, ct, ("$owner", owner), ("$until", ReportingDb.Date(leaseUntil)), ("$attempts", job.Attempts),
            ("$batch", job.BatchId), ("$revision", job.Revision), ("$generation", job.Generation)).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        transaction.Commit();
        return job;
    }

    /// <inheritdoc />
    public async Task<bool> RenewAsync(CleanupReviewJob job, DateTimeOffset now, DateTimeOffset leaseUntil, CancellationToken ct)
    {
        ValidateLease(job.Owner, now, leaseUntil);
        await using var connection = await OpenAsync(false, ct).ConfigureAwait(false);
        await using var command = ReportingDb.Command(connection, null, """
            UPDATE cleanup_review_jobs SET lease_until=$until WHERE batch=$batch AND revision=$revision AND generation=$generation
              AND status='running' AND owner=$owner AND lease_until>$now
              AND EXISTS(SELECT 1 FROM documents WHERE type='CleanupBatch' AND id=$batch
                AND json_extract(json,'$.revision')=$revision AND json_extract(json,'$.status') IN ('waiting','ready')
                AND json_extract(json,'$.cancellationRequestedAt') IS NULL
                AND julianday(json_extract(json,'$.deleteAfter'))=$deadline)
              AND NOT EXISTS(SELECT 1 FROM documents WHERE type='CleanupCancellation' AND id=$batch AND json_extract(json,'$.revision')=$revision)
            """, ("$until", ReportingDb.Date(leaseUntil)), ("$batch", job.BatchId), ("$revision", job.Revision),
            ("$generation", job.Generation), ("$owner", job.Owner), ("$now", ReportingDb.Date(now)), ("$deadline", ReportingDb.Date(job.Deadline)));
        return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }

    private static async Task<CleanupReviewStatus> StatusAsync(SqliteConnection connection, SqliteTransaction transaction,
        string batchId, DateTimeOffset now, CancellationToken ct)
    {
        await using var command = ReportingDb.Command(connection, transaction, """
            SELECT json_extract(d.json,'$.revision'),json_extract(d.json,'$.status'),
              julianday(json_extract(d.json,'$.deleteAfter')),json_extract(d.json,'$.cancellationRequestedAt'),
              EXISTS(SELECT 1 FROM documents c WHERE c.type='CleanupCancellation' AND c.id=d.id
                AND json_extract(c.json,'$.revision')=json_extract(d.json,'$.revision')),
              j.revision,j.generation,j.status,j.phase,j.eligible_at,
              r.generation,r.checked_at,r.expires_at,r.valid_until,r.provisional,r.total_count,r.eligible_count,r.id,r.consumed_at,
              r.evidence_generation=(SELECT generation FROM cleanup_review_evidence WHERE id=1),r.revision
            FROM documents d LEFT JOIN cleanup_review_jobs j ON j.batch=d.id
              LEFT JOIN cleanup_review_results r ON r.id=(SELECT id FROM cleanup_review_results WHERE batch=d.id ORDER BY generation DESC LIMIT 1)
            WHERE d.type='CleanupBatch' AND d.id=$batch
            """, ("$batch", batchId));
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            throw new ReportingException("Plan not found.", 404);
        }
        var revision = reader.GetInt32(0);
        var phase = reader.GetString(1);
        var deadline = ReportingDb.Date(reader[2]);
        var cancelled = phase == "cancelled" || !reader.IsDBNull(3) || reader.GetBoolean(4);
        var unavailable = cancelled || phase is "completed" or "queued" or "executing";
        var generation = reader.IsDBNull(6) ? 0 : reader.GetInt64(6);
        var completed = reader.IsDBNull(10) ? (long?)null : reader.GetInt64(10);
        var expires = ReportingDb.Date(reader[12]);
        var validUntil = ReportingDb.Date(reader[13]);
        var provisional = !reader.IsDBNull(14) && reader.GetBoolean(14);
        var matching = !reader.IsDBNull(5) && reader.GetInt32(5) == revision && !reader.IsDBNull(20) && reader.GetInt32(20) == revision && completed == generation;
        var fresh = matching && !reader.IsDBNull(19) && reader.GetBoolean(19) && expires > now && validUntil > now && reader.IsDBNull(18);
        var state = reader[7] as string ?? "scheduled";
        var authoritative = !unavailable && phase == "ready" && deadline <= now && state == "current" && fresh && !provisional;
        if (cancelled)
        {
            state = "cancelled";
        }
        else if (unavailable || state == "cancelled" || !reader.IsDBNull(5) && reader.GetInt32(5) != revision || state == "current" && !fresh)
        {
            state = "stale";
        }
        return new(batchId, revision, generation, completed, state, reader[8] as string ?? "scheduled",
            ReportingDb.Date(reader[9]), ReportingDb.Date(reader[11]), expires,
            deadline is { } end ? Math.Max(0, (end - now).TotalSeconds) : 0, !fresh || provisional || unavailable || state != "current",
            authoritative, reader.IsDBNull(15) ? 0 : reader.GetInt32(15), reader.IsDBNull(16) ? 0 : reader.GetInt32(16), reader[17] as string);
    }

    private async Task<SqliteConnection> OpenAsync(bool readOnly, CancellationToken ct)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWrite,
            DefaultTimeout = 30
        }.ToString());
        try
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static void ValidateLease(string owner, DateTimeOffset now, DateTimeOffset leaseUntil)
    {
        if (string.IsNullOrWhiteSpace(owner) || owner.Length > 100 || leaseUntil <= now || leaseUntil > now.AddMinutes(5))
        {
            throw new ArgumentException("Choose a bounded cleanup preparation worker lease.");
        }
    }
}
