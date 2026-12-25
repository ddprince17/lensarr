using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>Dedicated indexed preparation claims and metadata-only status reads without provider I/O.</summary>
/// <param name="path">The initialized canonical database.</param>
/// <param name="clock">The authoritative final-commit clock.</param>
/// <param name="changes">Optional post-commit notice wakeups; never authority.</param>
public sealed class SqliteCleanupReviewStore(string path, TimeProvider? clock = null, NoticeChangeSignal? changes = null) : ICleanupReviewStore
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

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
            SELECT EXISTS(SELECT 1 FROM cleanup_review_jobs WHERE batch=$batch AND status IN ('queued','running'))
            """, ("$batch", batchId));
        var busy = Convert.ToInt32(await inflight.ExecuteScalarAsync(ct).ConfigureAwait(false)) == 1;
        // Only the worker reclaims an expired lease. Request retries and modal lifetime
        // never replace active generations or touch their durable timing/ownership.
        if (busy)
        {
            return current;
        }
        // Opening a previous review is display-only, even when stale, expired or failed.
        // A scheduled first attempt may still be promoted once when no result has run.
        var reusable = !refresh && (current.ReviewId is not null ||
            current.RequestedGeneration > 0 && current.Status != "scheduled");
        var superseded = lastSeenGeneration is { } seen && current.RequestedGeneration > seen && current.CanConfirm;
        if (reusable || superseded)
        {
            return current;
        }
        if (current.Status == "scheduled" && current.RequestedGeneration > 0 && current.CompletedGeneration is null)
        {
            await ReportingDb.ExecuteAsync(connection, transaction,
                "UPDATE cleanup_review_jobs SET status='queued',phase='queued',eligible_at=$now,requested_at=$now " +
                "WHERE batch=$batch AND revision=$revision AND status='scheduled'", ct,
                ("$now", ReportingDb.Date(now)), ("$batch", batchId), ("$revision", expectedRevision)).ConfigureAwait(false);
            var promoted = await StatusAsync(connection, transaction, batchId, now, ct).ConfigureAwait(false);
            transaction.Commit();
            return promoted;
        }
        await ReportingDb.ExecuteAsync(connection, transaction, """
            INSERT INTO cleanup_review_jobs(batch,revision,generation,status,phase,eligible_at,requested_at,deadline,deadline_stamp,ready_requested)
            SELECT id,$revision,1,'queued','queued',$now,$now,julianday(json_extract(json,'$.deleteAfter')),json_extract(json,'$.deleteAfter'),json_extract(json,'$.status')='ready'
            FROM documents WHERE type='CleanupBatch' AND id=$batch
            ON CONFLICT(batch) DO UPDATE SET revision=excluded.revision,generation=cleanup_review_jobs.generation+1,
              status='queued',phase='queued',eligible_at=excluded.eligible_at,requested_at=excluded.requested_at,
              deadline=excluded.deadline,deadline_stamp=excluded.deadline_stamp,ready_requested=excluded.ready_requested,owner=NULL,lease_until=NULL,attempts=0,error=NULL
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
            SELECT batch,revision,generation,attempts,deadline_stamp,ready_requested FROM cleanup_review_jobs
            WHERE coalesce((SELECT ready FROM cleanup_plan_index WHERE id=1 AND version=1),0)=1 AND batch IN (
              SELECT batch FROM (SELECT batch FROM cleanup_review_jobs
                WHERE status IN ('queued','scheduled') AND eligible_at<=max($now,julianday($instant)) ORDER BY eligible_at,batch LIMIT 1)
              UNION ALL SELECT batch FROM (SELECT batch FROM cleanup_review_jobs
                WHERE status='running' AND lease_until<=$now ORDER BY lease_until,batch LIMIT 1))
            ORDER BY eligible_at,batch LIMIT 1
            """, ("$now", ReportingDb.Date(now)), ("$instant", now.ToString("O")));
        CleanupReviewJob? job;
        await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            job = await reader.ReadAsync(ct).ConfigureAwait(false)
                ? new(reader.GetString(0), reader.GetInt32(1), reader.GetInt64(2), owner, leaseUntil,
                    reader.GetInt32(3) + 1, DateTimeOffset.Parse(reader.GetString(4), System.Globalization.CultureInfo.InvariantCulture), reader.GetString(4), reader.GetBoolean(5)) : null;
        }
        // The schedule trigger rounds to SQLite milliseconds. Always honor the exact captured deadline.
        if (job is null || job.ForReady && job.Deadline > now)
        {
            return null;
        }
        await using var canonical = ReportingDb.Command(connection, transaction, """
            SELECT EXISTS(SELECT 1 FROM documents d WHERE d.type='CleanupBatch' AND d.id=$batch
              AND json_extract(d.json,'$.revision')=$revision AND json_extract(d.json,'$.status') IN ('waiting','ready')
              AND json_extract(d.json,'$.deleteAfter')=$deadline
              AND json_extract(d.json,'$.cancellationRequestedAt') IS NULL
              AND NOT EXISTS(SELECT 1 FROM documents c WHERE c.type='CleanupCancellation' AND c.id=d.id
                AND json_extract(c.json,'$.revision')=$revision))
            """, ("$batch", job.BatchId), ("$revision", job.Revision), ("$deadline", job.DeadlineStamp));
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
        await using var transaction = connection.BeginTransaction();
        // Lock acquisition can wait: never renew against a timestamp captured before that wait.
        var current = _clock.GetUtcNow();
        now = current > now ? current : now;
        if (leaseUntil <= now)
        {
            return false;
        }
        await using var command = ReportingDb.Command(connection, transaction, """
            UPDATE cleanup_review_jobs SET lease_until=$until WHERE batch=$batch AND revision=$revision AND generation=$generation
              AND status='running' AND owner=$owner AND lease_until>$now
              AND EXISTS(SELECT 1 FROM documents WHERE type='CleanupBatch' AND id=$batch
                AND json_extract(json,'$.revision')=$revision AND json_extract(json,'$.status') IN ('waiting','ready')
                AND json_extract(json,'$.cancellationRequestedAt') IS NULL
                AND json_extract(json,'$.deleteAfter')=$deadline)
              AND NOT EXISTS(SELECT 1 FROM documents WHERE type='CleanupCancellation' AND id=$batch AND json_extract(json,'$.revision')=$revision)
            """, ("$until", ReportingDb.Date(leaseUntil)), ("$batch", job.BatchId), ("$revision", job.Revision),
            ("$generation", job.Generation), ("$owner", job.Owner), ("$now", ReportingDb.Date(now)), ("$deadline", job.DeadlineStamp));
        var renewed = await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
        ct.ThrowIfCancellationRequested();
        transaction.Commit();
        return renewed;
    }

    /// <inheritdoc />
    public async Task<CleanupReviewEvidence?> CaptureAsync(CleanupReviewJob job, DateTimeOffset now, CancellationToken ct)
    {
        await using var connection = await OpenAsync(true, ct).ConfigureAwait(false);
        await ReportingDb.ConfigureAsync(connection, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        await using var owned = ReportingDb.Command(connection, transaction,
            "SELECT EXISTS(SELECT 1 FROM cleanup_review_jobs WHERE batch=$batch AND revision=$revision AND generation=$generation " +
            "AND status='running' AND owner=$owner AND lease_until>$now)", ("$batch", job.BatchId), ("$revision", job.Revision),
            ("$generation", job.Generation), ("$owner", job.Owner), ("$now", ReportingDb.Date(now)));
        if (Convert.ToInt32(await owned.ExecuteScalarAsync(ct).ConfigureAwait(false)) != 1)
        {
            return null;
        }
        var batch = (await ReportingDb.ReadAsync<CleanupBatch>(connection, transaction,
            "SELECT json FROM documents WHERE type='CleanupBatch' AND id=$id", ct, ("$id", job.BatchId)).ConfigureAwait(false)).SingleOrDefault();
        var cancellation = (await ReportingDb.ReadAsync<CleanupCancellation>(connection, transaction,
            "SELECT json FROM documents WHERE type='CleanupCancellation' AND id=$id", ct, ("$id", job.BatchId)).ConfigureAwait(false)).SingleOrDefault();
        if (batch is null || batch.Revision != job.Revision || batch.Status is not (BatchStatus.Waiting or BatchStatus.Ready) ||
            batch.NoticesCompletedAt is null || batch.DeleteAfter is null || batch.DeleteAfter.Value != job.Deadline ||
            batch.CancellationRequestedAt is not null || cancellation?.Revision == batch.Revision || batch.ExecutionConfirmedAt is not null)
        {
            return null;
        }
        await using var generationQuery = ReportingDb.Command(connection, transaction, "SELECT generation FROM cleanup_review_evidence WHERE id=1");
        var generation = (long)(await generationQuery.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        var connections = await ReportingDb.ReadAsync<Connection>(connection, transaction,
            "SELECT json FROM documents WHERE type='Connection'", ct).ConfigureAwait(false);
        var validUntil = batch.DeleteAfter.Value > now && batch.DeleteAfter.Value < now.AddMinutes(15)
            ? batch.DeleteAfter.Value : now.AddMinutes(15);
        if (batch.NoticeRecipientIds.Length > 0)
        {
            var facts = await ReportingNoticeRecipients.ReadAsync(connection, transaction, batch.NoticeRecipientIds, ct).ConfigureAwait(false);
            var deliveries = await ReportingDb.ReadAsync<ReportDelivery>(connection, transaction,
                "SELECT json FROM documents WHERE type='ReportDelivery' AND json_extract(json,'$.batchId')=$batch AND json_extract(json,'$.batchRevision')=$revision", ct,
                ("$batch", batch.Id), ("$revision", batch.Revision)).ConfigureAwait(false);
            var approvals = await ReportingNoticeAcknowledgements.ReadAsync(connection, transaction, batch, ct).ConfigureAwait(false);
            var revoked = await ReportingNoticeAcknowledgements.ReadScopeRevocationsAsync(connection, transaction, deliveries, ct).ConfigureAwait(false);
            if (!NoticeRecipientSafety.ReadinessWithBindings(batch, connections, facts.Accounts, facts.People, deliveries, approvals, now, revoked))
            {
                throw new ReportingException("Captured recipient obligations require current review or fresh permission verification. Prepare a fresh review after resolving them.", 409);
            }
            foreach (var person in facts.People.Where(person => batch.NoticeRecipientIds.Contains(person.Id) &&
                !batch.NoticeExclusions.Any(exclusion => exclusion.PersonId == person.Id)))
            {
                var delivery = deliveries.SingleOrDefault(delivery => delivery.PersonId == person.Id);
                var requirements = delivery?.CurrentNoticeScopeCapture?.QualifiedScopeRequirements ??
                    (delivery?.RecipientAcknowledgementId is not null ? delivery.LibraryAccessRequirements :
                    batch.Targets.Any(target => target.LibraryIds.Length == 0) ? [] :
                    batch.Targets.Where(target => target.LibraryIds.Any(person.AllowedLibraryIds.Contains)).Select(target => target.LibraryIds).ToArray());
                var until = requirements.Length == 0 && batch.Targets.All(target => target.LibraryIds.Length > 0) && delivery?.RecipientAcknowledgementId is null
                    ? DateTimeOffset.MaxValue : CleanupReviewFreshness.PermissionUntil(person, requirements, now);
                validUntil = until < validUntil ? until : validUntil;
            }
        }
        var candidates = await ReportingCleanupReview.ReadAsync(connection, transaction, batch, now, ct,
            until => validUntil = until < validUntil ? until : validUntil).ConfigureAwait(false);
        await using var protectionExpiry = ReportingDb.Command(connection, transaction,
            "SELECT min(r.expires) FROM reporting_cleanup_rules r JOIN reporting_protections p ON p.rule=r.id " +
            "WHERE p.title IN (SELECT value FROM json_each($roots)) AND r.expires>$now",
            ("$roots", System.Text.Json.JsonSerializer.Serialize(candidates.Select(candidate => CleanupScopes.ParentKey(candidate.Metrics.Item.Key)).Distinct())),
            ("$now", ReportingDb.Date(now)));
        var protectionUntil = ReportingDb.Date((await protectionExpiry.ExecuteScalarAsync(ct).ConfigureAwait(false))!);
        if (protectionUntil is { } protectionBoundary && protectionBoundary < validUntil)
        {
            validUntil = protectionBoundary.AddMilliseconds(-1);
        }
        var settings = (await ReportingDb.ReadAsync<AppSettings>(connection, transaction,
            "SELECT json FROM documents WHERE type='AppSettings' AND id='settings'", ct).ConfigureAwait(false)).SingleOrDefault() ?? new();
        var sourceConnections = candidates.SelectMany(candidate => candidate.Metrics.Item.Sources).Select(source => source.ConnectionId).ToHashSet(StringComparer.Ordinal);
        foreach (var source in connections.Where(connection => sourceConnections.Contains(connection.Id) && connection.LastSuccessfulSync is not null))
        {
            var until = source.LastSuccessfulSync!.Value.AddMinutes(Math.Max(settings.SyncMinutes * 2, 120));
            validUntil = until > now && until < validUntil ? until : validUntil;
        }
        return new(batch, generation, candidates, connections, validUntil, now);
    }

    /// <inheritdoc />
    public async Task<CleanupCandidate[]> PreviewAsync(CleanupBatch selection, DateTimeOffset now, CancellationToken ct)
    {
        await using var connection = await OpenAsync(true, ct).ConfigureAwait(false);
        await ReportingDb.ConfigureAsync(connection, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        return await ReportingCleanupReview.ReadAsync(connection, transaction, selection, now, ct, verifyFingerprint: false, includeWarnings: true).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<CleanupTargetEvidence?> ReadTargetAsync(CleanupBatch batch, CleanupTarget target, DateTimeOffset now, CancellationToken ct)
    {
        await using var connection = await OpenAsync(true, ct).ConfigureAwait(false);
        await ReportingDb.ConfigureAsync(connection, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        return await ReportingCleanupReview.ReadTargetAsync(connection, transaction, batch, target, now, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<bool> CompleteAsync(CleanupReviewJob job, CleanupReviewEvidence evidence, CleanupExecutionReview review,
        DateTimeOffset now, CancellationToken ct)
    {
        await using var connection = await OpenAsync(false, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        var completed = await ReportingCleanupReviewResults.CompleteAsync(connection, transaction, job, evidence, review, now, _clock, ct).ConfigureAwait(false);
        if (completed)
        {
            transaction.Commit();
        }
        return completed;
    }

    /// <inheritdoc />
    public async Task<bool> FailAsync(CleanupReviewJob job, DateTimeOffset now, CancellationToken ct)
    {
        await using var connection = await OpenAsync(false, ct).ConfigureAwait(false);
        await using var command = ReportingDb.Command(connection, null,
            "UPDATE cleanup_review_jobs SET status='failed',phase='failed',error='Review checks could not be completed. Refresh checks after reviewing current plan and connection status.',owner=NULL,lease_until=NULL " +
            "WHERE batch=$batch AND revision=$revision AND generation=$generation AND owner=$owner AND status='running' AND lease_until>$now",
            ("$batch", job.BatchId), ("$revision", job.Revision), ("$generation", job.Generation), ("$owner", job.Owner), ("$now", ReportingDb.Date(now)));
        return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }

    /// <inheritdoc />
    public async Task<CleanupReviewPage<CleanupReviewItem>> ItemsAsync(string batchId, int revision, long generation,
        ListingRequest request, DateTimeOffset now, CancellationToken ct)
    {
        await using var connection = await OpenAsync(true, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        var status = await StatusAsync(connection, transaction, batchId, now, ct).ConfigureAwait(false);
        return await ReportingCleanupReviewResults.PageAsync<CleanupReviewItem>(connection, transaction, batchId, revision, generation,
            "cleanup_review_items", null, null, request, now, status, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<CleanupReviewPage<CleanupAction>> ActionsAsync(string batchId, int revision, long generation, int itemPosition,
        ListingRequest request, DateTimeOffset now, CancellationToken ct)
    {
        await using var connection = await OpenAsync(true, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        var status = await StatusAsync(connection, transaction, batchId, now, ct).ConfigureAwait(false);
        return await ReportingCleanupReviewResults.PageAsync<CleanupAction>(connection, transaction, batchId, revision, generation,
            "cleanup_review_actions", itemPosition, null, request, now, status, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<CleanupReviewPage<MediaFile>> FilesAsync(string batchId, int revision, long generation, int itemPosition, int actionPosition,
        ListingRequest request, DateTimeOffset now, CancellationToken ct)
    {
        await using var connection = await OpenAsync(true, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        var status = await StatusAsync(connection, transaction, batchId, now, ct).ConfigureAwait(false);
        return await ReportingCleanupReviewResults.PageAsync<MediaFile>(connection, transaction, batchId, revision, generation,
            "cleanup_review_files", itemPosition, actionPosition, request, now, status, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<CleanupReviewPage<string>> EpisodesAsync(string batchId, int revision, long generation, int itemPosition,
        ListingRequest request, DateTimeOffset now, CancellationToken ct)
    {
        await using var connection = await OpenAsync(true, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        var status = await StatusAsync(connection, transaction, batchId, now, ct).ConfigureAwait(false);
        return await ReportingCleanupReviewResults.PageAsync<string>(connection, transaction, batchId, revision, generation,
            "cleanup_review_episode_labels", itemPosition, null, request, now, status, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<CleanupExecutionReview> ManifestAsync(string batchId, string reviewId, int revision, bool requireConsumed, CancellationToken ct)
    {
        await using var connection = await OpenAsync(true, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        return await ReportingCleanupReviewResults.ManifestAsync(connection, transaction, batchId, reviewId, revision, requireConsumed, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task ConsumeAsync(string batchId, string reviewId, string actor, DateTimeOffset now, CancellationToken ct)
    {
        await using var connection = await OpenAsync(false, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        await ReportingCleanupReviewConfirmation.ConsumeAsync(connection, transaction, batchId, reviewId, actor, now, _clock, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        transaction.Commit();
        changes?.Committed([nameof(CleanupBatch)]);
    }

    /// <inheritdoc />
    public async Task ReleaseAsync(string batchId, string reviewId, DateTimeOffset now, CancellationToken ct)
    {
        await using var connection = await OpenAsync(false, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        await ReportingCleanupReviewConfirmation.ReleaseAsync(connection, transaction, batchId, reviewId, now, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        transaction.Commit();
        changes?.Committed([nameof(CleanupBatch)]);
    }

    /// <inheritdoc />
    public async Task<bool> PhaseAsync(CleanupReviewJob job, string phase, DateTimeOffset now, CancellationToken ct)
    {
        if (phase is not ("refreshingSources" or "checkingScope" or "checkingOperations" or "saving"))
        {
            throw new ArgumentException("Choose a known cleanup preparation phase.", nameof(phase));
        }
        await using var connection = await OpenAsync(false, ct).ConfigureAwait(false);
        await using var command = ReportingDb.Command(connection, null,
            "UPDATE cleanup_review_jobs SET phase=$phase WHERE batch=$batch AND revision=$revision AND generation=$generation " +
            "AND status='running' AND owner=$owner AND lease_until>$now", ("$phase", phase), ("$batch", job.BatchId),
            ("$revision", job.Revision), ("$generation", job.Generation), ("$owner", job.Owner), ("$now", ReportingDb.Date(now)));
        return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }

    /// <inheritdoc />
    public async Task<int> CatchUpAsync(int limit, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, 100);
        await using var connection = await OpenAsync(false, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        await using var state = ReportingDb.Command(connection, transaction,
            "SELECT done,cursor_phase,cursor_deadline,cursor_id,high_phase,high_deadline,high_id FROM cleanup_review_catchup WHERE id=1 AND version=1");
        string? cursorPhase;
        object cursorDeadline;
        string? cursorId;
        string? highPhase;
        object highDeadline;
        string? highId;
        await using (var reader = await state.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(ct).ConfigureAwait(false) || reader.GetBoolean(0))
            {
                return 0;
            }
            cursorPhase = reader[1] as string;
            cursorDeadline = reader[2];
            cursorId = reader[3] as string;
            highPhase = reader[4] as string;
            highDeadline = reader[5];
            highId = reader[6] as string;
        }
        if (highId is null)
        {
            await using var high = ReportingDb.Command(connection, transaction, """
                SELECT json_extract(json,'$.status'),julianday(json_extract(json,'$.deleteAfter')),id FROM documents
                WHERE type='CleanupBatch' AND json_extract(json,'$.status') IN ('waiting','ready')
                  AND julianday(json_extract(json,'$.deleteAfter')) IS NOT NULL
                ORDER BY json_extract(json,'$.status') DESC,julianday(json_extract(json,'$.deleteAfter')) DESC,id DESC LIMIT 1
                """);
            await using (var reader = await high.ExecuteReaderAsync(ct).ConfigureAwait(false))
            {
                if (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    highPhase = reader.GetString(0);
                    highDeadline = reader[1];
                    highId = reader.GetString(2);
                }
            }
            if (highId is null)
            {
                await ReportingDb.ExecuteAsync(connection, transaction, "UPDATE cleanup_review_catchup SET done=1 WHERE id=1", ct).ConfigureAwait(false);
                transaction.Commit();
                return 0;
            }
            await ReportingDb.ExecuteAsync(connection, transaction,
                "UPDATE cleanup_review_catchup SET high_phase=$phase,high_deadline=$deadline,high_id=$id WHERE id=1", ct,
                ("$phase", highPhase), ("$deadline", highDeadline), ("$id", highId)).ConfigureAwait(false);
        }
        var activePhase = cursorPhase ?? "ready";
        var keys = new List<string>();
        await using (var page = ReportingDb.Command(connection, transaction, CatchUpPageSql(cursorId is not null, activePhase == highPhase, Equals(cursorDeadline, highDeadline)),
            ("$phase", activePhase), ("$cursorPhase", cursorPhase), ("$cursorDeadline", cursorDeadline), ("$cursorId", cursorId),
            ("$highPhase", highPhase), ("$highDeadline", highDeadline), ("$highId", highId), ("$limit", limit)))
        {
            await using var reader = await page.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                cursorPhase = reader.GetString(0);
                cursorDeadline = reader[1];
                cursorId = reader.GetString(2);
                keys.Add(cursorId);
            }
        }
        if (keys.Count > 0)
        {
            // The selected header page bounds all further work, even when every header is cancelled or already scheduled.
            await ReportingDb.ExecuteAsync(connection, transaction, """
                INSERT INTO cleanup_review_jobs(batch,revision,generation,status,phase,eligible_at,requested_at,deadline,deadline_stamp,ready_requested)
                SELECT d.id,json_extract(d.json,'$.revision'),1,
                  CASE WHEN json_extract(d.json,'$.status')='ready' THEN 'queued' ELSE 'scheduled' END,'scheduled',
                  CASE WHEN json_extract(d.json,'$.status')='ready' THEN julianday(json_extract(d.json,'$.deleteAfter'))
                    ELSE max(julianday(json_extract(d.json,'$.noticesCompletedAt')),
                      julianday(json_extract(d.json,'$.deleteAfter'))-(SELECT lead_hours/24.0 FROM cleanup_review_config WHERE id=1)) END,
                  $now,julianday(json_extract(d.json,'$.deleteAfter')),json_extract(d.json,'$.deleteAfter'),json_extract(d.json,'$.status')='ready'
                FROM documents d WHERE d.type='CleanupBatch' AND d.id IN (SELECT value FROM json_each($keys))
                  AND json_extract(d.json,'$.status') IN ('waiting','ready') AND json_extract(d.json,'$.noticesCompletedAt') IS NOT NULL
                  AND json_extract(d.json,'$.cancellationRequestedAt') IS NULL
                  AND NOT EXISTS(SELECT 1 FROM documents c WHERE c.type='CleanupCancellation' AND c.id=d.id
                    AND json_extract(c.json,'$.revision')=json_extract(d.json,'$.revision'))
                ON CONFLICT(batch) DO NOTHING
                """, ct, ("$keys", System.Text.Json.JsonSerializer.Serialize(keys)), ("$now", ReportingDb.Date(now))).ConfigureAwait(false);
        }
        var done = activePhase == highPhase && (keys.Count < limit || Equals(cursorDeadline, highDeadline) && cursorId == highId);
        if (keys.Count < limit && activePhase != highPhase)
        {
            cursorPhase = highPhase;
            cursorDeadline = DBNull.Value;
            cursorId = null;
        }
        await ReportingDb.ExecuteAsync(connection, transaction,
            "UPDATE cleanup_review_catchup SET cursor_phase=$phase,cursor_deadline=$deadline,cursor_id=$id,done=$done WHERE id=1", ct,
            ("$phase", cursorPhase), ("$deadline", cursorDeadline), ("$id", cursorId), ("$done", done ? 1 : 0)).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        transaction.Commit();
        return keys.Count;
    }

    internal static string CatchUpPageSql(bool hasCursor, bool boundedHigh = true, bool cursorAtHighDate = false)
    {
        const string date = "julianday(json_extract(json,'$.deleteAfter'))";
        const string select = "SELECT json_extract(json,'$.status') phase,julianday(json_extract(json,'$.deleteAfter')) deadline,id FROM documents " +
            "WHERE type='CleanupBatch' AND json_extract(json,'$.status')=$phase AND julianday(json_extract(json,'$.deleteAfter')) IS NOT NULL";
        static string Page(string predicate, string order = "deadline,id") => "SELECT * FROM (" + select + predicate + " ORDER BY " + order + " LIMIT $limit)";
        if (hasCursor && boundedHigh && cursorAtHighDate)
        {
            return select + " AND " + date + "=$cursorDeadline AND id>$cursorId AND id<=$highId ORDER BY id LIMIT $limit";
        }
        if (!hasCursor && !boundedHigh)
        {
            return select + " ORDER BY deadline,id LIMIT $limit";
        }
        var branches = new List<string>();
        if (hasCursor)
        {
            branches.Add(Page(" AND " + date + "=$cursorDeadline AND id>$cursorId", "id"));
        }
        branches.Add(Page((hasCursor ? " AND " + date + ">$cursorDeadline" : "") +
            (boundedHigh ? " AND " + date + "<$highDeadline" : "")));
        if (boundedHigh)
        {
            branches.Add(Page(" AND " + date + "=$highDeadline AND id<=$highId", "id"));
        }
        // Expression-index tuple comparisons only sought the phase on this SQLite version.
        // Each explicit range seeks the whole index and contributes at most one bounded page.
        return "SELECT * FROM (" + string.Join(" UNION ALL ", branches) + ") ORDER BY deadline,id LIMIT $limit";
    }

    private static async Task<CleanupReviewStatus> StatusAsync(SqliteConnection connection, SqliteTransaction transaction,
        string batchId, DateTimeOffset now, CancellationToken ct)
    {
        await using var command = ReportingDb.Command(connection, transaction, """
            SELECT json_extract(d.json,'$.revision'),json_extract(d.json,'$.status'),
              json_extract(d.json,'$.deleteAfter'),json_extract(d.json,'$.cancellationRequestedAt'),
              EXISTS(SELECT 1 FROM documents c WHERE c.type='CleanupCancellation' AND c.id=d.id
                AND json_extract(c.json,'$.revision')=json_extract(d.json,'$.revision')),
              j.revision,j.generation,j.status,j.phase,j.eligible_at,
              r.generation,r.checked_at,r.expires_at,r.valid_until,r.provisional,r.total_count,r.eligible_count,r.id,r.consumed_at,
              r.evidence_generation=(SELECT generation FROM cleanup_review_evidence WHERE id=1),r.revision,
              coalesce((SELECT ready FROM cleanup_plan_index WHERE id=1 AND version=1),0)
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
        var deadline = reader[2] is string timestamp ? DateTimeOffset.Parse(timestamp, System.Globalization.CultureInfo.InvariantCulture) : (DateTimeOffset?)null;
        var cancelled = phase == "cancelled" || !reader.IsDBNull(3) || reader.GetBoolean(4);
        var unavailable = cancelled || phase is "completed" or "queued" or "executing";
        var generation = reader.IsDBNull(6) ? 0 : reader.GetInt64(6);
        var completed = reader.IsDBNull(10) ? (long?)null : reader.GetInt64(10);
        var expires = ReportingDb.Date(reader[12]);
        var validUntil = ReportingDb.Date(reader[13]);
        var provisional = !reader.IsDBNull(14) && reader.GetBoolean(14);
        var matching = !reader.IsDBNull(5) && reader.GetInt32(5) == revision && !reader.IsDBNull(20) && reader.GetInt32(20) == revision && completed == generation;
        var fresh = reader.GetBoolean(21) && matching && !reader.IsDBNull(19) && reader.GetBoolean(19) && expires > now && validUntil > now && reader.IsDBNull(18);
        var state = reader[7] as string ?? "scheduled";
        var authoritative = !unavailable && phase == "ready" && deadline <= now && state == "current" && fresh && !provisional && !reader.IsDBNull(16) && reader.GetInt32(16) > 0;
        if (state == "awaitingReady")
        {
            state = "provisional";
        }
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
            await ReportingDb.ConfigureAsync(connection, ct).ConfigureAwait(false);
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
