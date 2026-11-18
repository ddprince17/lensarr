using System.Text.Json;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>Reads only bounded, due notice documents through the outbox status/time index.</summary>
/// <param name="path">The configured reporting database.</param>
/// <param name="clock">The authoritative transaction-time clock, or the system clock.</param>
/// <param name="signal">Optional notification after a committed prepared queue.</param>
public sealed class SqliteNoticeOutbox(string path, TimeProvider? clock = null, NoticeChangeSignal? signal = null) : INoticeOutbox
{
    /// <inheritdoc />
    public Task<NoticeQueueResult> QueuePreparedAsync(CleanupBatch expectedBatch, AppSettings expectedSettings, ReportDelivery[] expectedDeliveries, StoredChange[] changes, CancellationToken ct) =>
        new SqliteNoticeQueueWriter(path, clock ?? TimeProvider.System, signal).CommitAsync(expectedBatch, expectedSettings, expectedDeliveries, changes, ct);

    /// <inheritdoc />
    public async Task<(ReportDelivery[] Items, int Remaining)> FailedBatchAsync(string batchId, int revision, string? afterId, CancellationToken ct)
    {
        if (batchId.Length > 300 || afterId?.Length > 300)
        {
            throw new ReportingException("Choose a valid failed-notice review page.");
        }
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly }.ToString());
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        const string predicate = "type='ReportDelivery' AND json_extract(json,'$.batchId')=$batch AND json_extract(json,'$.batchRevision')=$revision AND json_extract(json,'$.status')='failed' AND id>$after";
        var rows = await ReportingDb.ReadAsync<ReportDelivery>(connection, transaction, "SELECT json FROM documents WHERE " + predicate + " ORDER BY id LIMIT 100", ct,
            ("$batch", batchId), ("$revision", revision), ("$after", afterId ?? "")).ConfigureAwait(false);
        await using var command = ReportingDb.Command(connection, transaction, "SELECT count(*) FROM documents WHERE " + predicate,
            ("$batch", batchId), ("$revision", revision), ("$after", afterId ?? ""));
        var count = Convert.ToInt32(await command.ExecuteScalarAsync(ct).ConfigureAwait(false));
        return (rows, Math.Max(0, count - rows.Length));
    }

    /// <inheritdoc />
    public async Task<int> RetryFailedAsync(ReportDelivery[] expected, CleanupBatch batch, string actor, CancellationToken ct)
    {
        if (expected.Length is < 1 or > 100 || expected.Select(delivery => delivery.Id).Distinct(StringComparer.Ordinal).Count() != expected.Length)
        {
            throw new ReportingException("Review between one and one hundred exact failed notices before retrying.");
        }
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWrite, DefaultTimeout = 5 }.ToString());
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await ReportingDb.ConfigureAsync(connection, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        var smtp = await ReadAsync<SmtpDispatchState>(connection, transaction, SmtpDispatchLease.StateId, ct).ConfigureAwait(false);
        var currentBatch = await ReadAsync<CleanupBatch>(connection, transaction, batch.Id, ct).ConfigureAwait(false);
        var cancellation = await ReadAsync<CleanupCancellation>(connection, transaction, batch.Id, ct).ConfigureAwait(false);
        if (currentBatch is null || ModelJson.Change(currentBatch).Json != ModelJson.Change(batch).Json || cancellation?.Revision == batch.Revision)
        {
            throw new ReportingException("The plan changed during retry review. Refresh its current revision; nothing was queued.", 409);
        }
        var rows = (await ReportingDb.ReadAsync<ReportDelivery>(connection, transaction,
            "SELECT json FROM documents WHERE type='ReportDelivery' AND id IN (SELECT value FROM json_each($ids))", ct,
            ("$ids", JsonSerializer.Serialize(expected.Select(delivery => delivery.Id)))).ConfigureAwait(false)).ToDictionary(delivery => delivery.Id, StringComparer.Ordinal);
        var people = (await ReportingDb.ReadAsync<Person>(connection, transaction,
            "SELECT json FROM documents WHERE type='Person' AND id IN (SELECT value FROM json_each($ids))", ct,
            ("$ids", JsonSerializer.Serialize(expected.Select(delivery => delivery.PersonId).Distinct()))).ConfigureAwait(false)).ToDictionary(person => person.Id, StringComparer.Ordinal);
        var approvals = await ReportingNoticeAcknowledgements.ReadAsync(connection, transaction, batch, ct).ConfigureAwait(false);
        var accesses = new List<PublicNoticeAccess>();
        foreach (var delivery in expected)
        {
            if (!rows.TryGetValue(delivery.Id, out var current) || current.BatchId != batch.Id || ModelJson.Change(current).Json != ModelJson.Change(delivery).Json)
            {
                throw new ReportingException("A reviewed delivery changed. Refresh its current state; nothing was queued.", 409);
            }
            var blocker = NoticeRetryRules.Blocker(current, currentBatch, now, smtpAvailableAt: smtp?.NextStartAt);
            if (blocker is not null)
            {
                throw new ReportingException(NoticeRetryRules.Message(blocker), 409);
            }
            var acknowledged = current.RecipientAcknowledgementId is { } acknowledgementId && people.TryGetValue(current.PersonId, out var approvedPerson) &&
                NoticeRecipientAcknowledgementBinding.Valid(approvals.Items.SingleOrDefault(approval => approval.Id == acknowledgementId),
                    approvals.RevokedIds.Contains(acknowledgementId), currentBatch, approvedPerson, current.RecipientAcknowledgementScope ?? "", now);
            if (!people.TryGetValue(current.PersonId, out var person) || person.MergedIntoId is not null || person.IsSystemIdentity ||
                current.RecipientAcknowledgementId is not null && !acknowledged ||
                !acknowledged && (person.LibraryAccessInvalidatedAt >= currentBatch.NoticesStartedAt || person.SystemIdentityInvalidatedAt >= currentBatch.NoticesStartedAt) ||
                !NoticeTokens.Equal(current.NoticePreferenceFingerprint, NoticeTokens.Preferences(person)) ||
                !PersonEmail.SameMailbox(person.Email, current.Recipient) || !LibraryAccessRules.RequirementsAvailable(person, current.LibraryAccessRequirements, now))
            {
                throw new ReportingException("Captured recipient authorization changed during retry review. Nothing was queued.", 409);
            }
            if (current.PublicNoticeGrantId is { } grantId)
            {
                var access = await SqlitePublicNoticeQueries.AccessAsync(connection, transaction, grantId, ct).ConfigureAwait(false);
                if (access is null || access.Grant.PersonId != current.PersonId || access.Grant.BatchId != batch.Id ||
                    access.Grant.Revision != batch.Revision || access.Grant.RecipientAcknowledgementId != current.RecipientAcknowledgementId ||
                    access.Grant.RecipientAcknowledgementScope != current.RecipientAcknowledgementScope || !NoticeLinkLifetime.Active(access, now))
                {
                    throw new ReportingException("The captured private notice is no longer available. Nothing was queued.", 409);
                }
                accesses.Add(access);
            }
        }
        var inventory = await ReportingReports.InventoryAsync(connection, transaction, currentBatch, ct, true).ConfigureAwait(false);
        if (!NoticeRecipientReviewProof.Matches(currentBatch, inventory))
        {
            throw new ReportingException("The exact frozen source or physical selection changed. Review the plan; nothing was queued.", 409);
        }
        foreach (var delivery in expected)
        {
            // Change only scheduling metadata. Keep the original subject, encrypted body, paired capabilities and attempt history.
            var queued = delivery with
            {
                Status = DeliveryStatus.Queued,
                Error = null,
                NextAttemptAt = delivery.NextAttemptAt > now ? delivery.NextAttemptAt : now,
                SmtpCycleStartAttemptCount = delivery.SmtpAttemptCount!.Value
            };
            await ReportingDb.ExecuteAsync(connection, transaction, "UPDATE documents SET json=$json,updated_at=$at WHERE type='ReportDelivery' AND id=$id", ct,
                ("$json", ModelJson.Change(queued).Json), ("$at", now.ToString("O")), ("$id", queued.Id)).ConfigureAwait(false);
        }
        var audit = new AuditEntry
        {
            Id = Guid.NewGuid().ToString("N"),
            At = now,
            Actor = actor,
            Action = "notice.failed-retry.queued",
            Detail = JsonSerializer.Serialize(new { BatchId = batch.Id, batch.Revision, Deliveries = expected.Select(delivery => new { delivery.Id, PreviousCycleStart = delivery.SmtpCycleStartAttemptCount, NewCycleStart = delivery.SmtpAttemptCount, delivery.SmtpClaimId }).ToArray(), Count = expected.Length }, ModelJson.Options)
        };
        await ReportingDb.ExecuteAsync(connection, transaction, "INSERT INTO documents(type,id,json,updated_at) VALUES('AuditEntry',$id,$json,$at)", ct,
            ("$id", audit.Id), ("$json", ModelJson.Change(audit).Json), ("$at", now.ToString("O"))).ConfigureAwait(false);
        var finalNow = (clock ?? TimeProvider.System).GetUtcNow();
        if (expected.Any(delivery => NoticeRetryRules.Blocker(delivery, currentBatch, finalNow, smtpAvailableAt: smtp?.NextStartAt) is not null ||
            !LibraryAccessRules.RequirementsAvailable(people[delivery.PersonId], delivery.LibraryAccessRequirements, finalNow)) ||
            accesses.Any(access => !NoticeLinkLifetime.Active(access, finalNow)))
        {
            throw new ReportingException("The original notice lifetime or permission freshness elapsed before retry committed. Nothing was queued.", 409);
        }
        ct.ThrowIfCancellationRequested();
        transaction.Commit();
        return expected.Length;
    }

    /// <inheritdoc />
    public async Task<bool> UpdateUnclaimedAsync(ReportDelivery expected, ReportDelivery outcome, string owner, DateTimeOffset now, CancellationToken ct)
    {
        if (outcome.Status is not (DeliveryStatus.Cancelled or DeliveryStatus.Failed or DeliveryStatus.Paused or DeliveryStatus.Uncertain))
        {
            throw new ArgumentException("Choose an explicit no-send state.", nameof(outcome));
        }
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWrite }.ToString());
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        var state = await ReadAsync<SmtpDispatchState>(connection, transaction, SmtpDispatchLease.StateId, ct).ConfigureAwait(false);
        var current = await ReadAsync<ReportDelivery>(connection, transaction, expected.Id, ct).ConfigureAwait(false);
        if (state is null || state.Owner != owner || state.LeaseUntil <= now || current is null ||
            current.Status is not (DeliveryStatus.Queued or DeliveryStatus.Deferred or DeliveryStatus.Paused) ||
            ModelJson.Change(current).Json != ModelJson.Change(expected).Json)
        {
            return false;
        }
        var changed = current with { Status = outcome.Status, Error = outcome.Error, NextAttemptAt = outcome.Status == DeliveryStatus.Paused ? outcome.NextAttemptAt : null };
        await PersistAsync(connection, transaction, changed, now, ct).ConfigureAwait(false);
        if (current.Status != changed.Status || current.Error != changed.Error)
        {
            await PersistAsync(connection, transaction, new AuditEntry
            {
                Id = Guid.NewGuid().ToString("N"),
                At = now,
                Actor = "notice-worker",
                Action = "notice.smtp." + changed.Status.ToString().ToLowerInvariant(),
                Detail = JsonSerializer.Serialize(new { DeliveryId = changed.Id, changed.BatchId, changed.BatchRevision, changed.PersonId, SmtpAttempts = changed.SmtpAttemptCount }, ModelJson.Options)
            }, now, ct).ConfigureAwait(false);
        }
        ct.ThrowIfCancellationRequested();
        transaction.Commit();
        return true;
    }

    /// <inheritdoc />
    public async Task<int> RecoverExpiredAsync(DateTimeOffset now, CancellationToken ct)
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWrite }.ToString());
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        var state = await ReadAsync<SmtpDispatchState>(connection, transaction, SmtpDispatchLease.StateId, ct).ConfigureAwait(false);
        var abandoned = await ReportingDb.ReadAsync<ReportDelivery>(connection, transaction, """
            SELECT json FROM documents WHERE type='ReportDelivery' AND json_extract(json,'$.status')='sending'
                AND ($owner IS NULL OR json_extract(json,'$.smtpClaimId') IS NOT $owner)
            ORDER BY id LIMIT 100
            """, ct, ("$owner", state is { Owner.Length: > 0 } && state.LeaseUntil > now ? state.Owner : null)).ConfigureAwait(false);
        foreach (var delivery in abandoned)
        {
            var uncertain = delivery with
            {
                Status = DeliveryStatus.Uncertain,
                NextAttemptAt = null,
                Error = "The SMTP claim was interrupted or expired. Acceptance is unknown; verify delivery before any separate manual resolution. Failed-only retry will not resend it."
            };
            await PersistAsync(connection, transaction, uncertain, now, ct).ConfigureAwait(false);
            await PersistAsync(connection, transaction, new AuditEntry
            {
                Id = Guid.NewGuid().ToString("N"),
                At = now,
                Actor = "notice-worker",
                Action = "notice.smtp.interrupted",
                Detail = JsonSerializer.Serialize(new { DeliveryId = delivery.Id, delivery.BatchId, delivery.BatchRevision, delivery.SmtpAttemptCount }, ModelJson.Options)
            }, now, ct).ConfigureAwait(false);
        }
        ct.ThrowIfCancellationRequested();
        transaction.Commit();
        return abandoned.Length;
    }

    private static async Task PersistAsync<T>(SqliteConnection connection, SqliteTransaction transaction, T entity, DateTimeOffset now, CancellationToken ct) where T : Entity
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO documents(type,id,json,updated_at) VALUES($type,$id,$json,$at) ON CONFLICT(type,id) DO UPDATE SET json=excluded.json,updated_at=excluded.updated_at";
        command.Parameters.AddWithValue("$type", typeof(T).Name);
        command.Parameters.AddWithValue("$id", entity.Id);
        command.Parameters.AddWithValue("$json", ModelJson.Change(entity).Json!);
        command.Parameters.AddWithValue("$at", now.ToUniversalTime().ToString("O"));
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<bool> CompleteClaimAsync(ReportDelivery outcome, string owner, DateTimeOffset now, CancellationToken ct)
    {
        if (outcome.Status is not (DeliveryStatus.Accepted or DeliveryStatus.Failed or DeliveryStatus.Deferred or DeliveryStatus.Uncertain))
        {
            throw new ArgumentException("Choose a terminal or safely deferred SMTP outcome.", nameof(outcome));
        }
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWrite }.ToString());
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        var current = await ReadAsync<ReportDelivery>(connection, transaction, outcome.Id, ct).ConfigureAwait(false);
        if (current is null || current.Status != DeliveryStatus.Sending || current.SmtpClaimId != owner)
        {
            return false;
        }
        var completed = current with
        {
            Status = outcome.Status,
            SentAt = outcome.Status == DeliveryStatus.Accepted ? now : null,
            Error = outcome.Status == DeliveryStatus.Accepted ? null : outcome.Error,
            SmtpStatusCode = outcome.SmtpStatusCode,
            SmtpFailureReason = outcome.SmtpFailureReason,
            NextAttemptAt = outcome.Status == DeliveryStatus.Deferred ? outcome.NextAttemptAt : null
        };
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE documents SET json=$json,updated_at=$at WHERE type='ReportDelivery' AND id=$id";
        command.Parameters.AddWithValue("$json", ModelJson.Change(completed).Json!);
        command.Parameters.AddWithValue("$at", now.ToUniversalTime().ToString("O"));
        command.Parameters.AddWithValue("$id", completed.Id);
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        var audit = new AuditEntry
        {
            Id = Guid.NewGuid().ToString("N"),
            At = now,
            Actor = "notice-worker",
            Action = "notice.smtp." + completed.Status.ToString().ToLowerInvariant(),
            Detail = JsonSerializer.Serialize(new { DeliveryId = completed.Id, completed.BatchId, completed.BatchRevision, completed.PersonId, Attempt = completed.SmtpAttemptCount, completed.NextAttemptAt }, ModelJson.Options)
        };
        command.Parameters.Clear();
        command.CommandText = "INSERT INTO documents(type,id,json,updated_at) VALUES('AuditEntry',$id,$json,$at)";
        command.Parameters.AddWithValue("$id", audit.Id);
        command.Parameters.AddWithValue("$json", ModelJson.Change(audit).Json!);
        command.Parameters.AddWithValue("$at", now.ToUniversalTime().ToString("O"));
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        transaction.Commit();
        return true;
    }

    /// <inheritdoc />
    public async Task<NoticeCompletionCandidate[]> CompletionCandidatesAsync(string? afterId, int limit, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, 100);
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly }.ToString());
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT b.json,(SELECT max(CASE WHEN json_extract(d.json,'$.status')='accepted' THEN json_extract(d.json,'$.sentAt')
                    WHEN json_extract(d.json,'$.status')='excluded' THEN json_extract(d.json,'$.excludedAt') END) FROM documents d
                WHERE d.type='ReportDelivery' AND json_extract(d.json,'$.batchId')=b.id
                    AND json_extract(d.json,'$.batchRevision')=json_extract(b.json,'$.revision')
                    AND json_extract(d.json,'$.status') IN ('accepted','excluded')
                    AND json_extract(d.json,'$.personId') IN (SELECT value FROM json_each(b.json,'$.noticeRecipientIds'))) AS accepted_at
            FROM documents b WHERE b.type='CleanupBatch' AND b.id>$after
                AND json_extract(b.json,'$.status')='notices' AND json_extract(b.json,'$.noticesCompletedAt') IS NULL
                AND json_array_length(b.json,'$.noticeRecipientIds')>0
                AND EXISTS(SELECT 1 FROM documents d WHERE d.type='ReportDelivery'
                    AND json_extract(d.json,'$.batchId')=b.id AND json_extract(d.json,'$.batchRevision')=json_extract(b.json,'$.revision')
                    AND json_extract(d.json,'$.status')='accepted'
                    AND json_extract(d.json,'$.personId') IN (SELECT value FROM json_each(b.json,'$.noticeRecipientIds')))
                AND NOT EXISTS(SELECT 1 FROM json_each(b.json,'$.noticeRecipientIds') r WHERE NOT EXISTS(
                    SELECT 1 FROM documents d WHERE d.type='ReportDelivery'
                        AND json_extract(d.json,'$.batchId')=b.id AND json_extract(d.json,'$.batchRevision')=json_extract(b.json,'$.revision')
                        AND json_extract(d.json,'$.personId')=r.value AND (json_extract(d.json,'$.status')='accepted' OR
                            json_extract(d.json,'$.status')='excluded' AND EXISTS(SELECT 1 FROM json_each(b.json,'$.noticeExclusions') e
                                WHERE json_extract(e.value,'$.personId')=r.value AND json_extract(e.value,'$.deliveryId')=d.id))))
            ORDER BY b.id LIMIT $limit
            """;
        command.Parameters.AddWithValue("$after", afterId ?? "");
        command.Parameters.AddWithValue("$limit", limit);
        var result = new List<NoticeCompletionCandidate>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            result.Add(new(JsonSerializer.Deserialize<CleanupBatch>(reader.GetString(0), ModelJson.Options)!,
                reader.IsDBNull(1) ? null : DateTimeOffset.Parse(reader.GetString(1), System.Globalization.CultureInfo.InvariantCulture)));
        }
        return [.. result];
    }

    /// <inheritdoc />
    public async Task<ReportDelivery?> TryClaimAsync(ReportDelivery expected, string owner, DateTimeOffset now, int maximumAttempts, CancellationToken ct)
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWrite }.ToString());
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        var state = await ReadAsync<SmtpDispatchState>(connection, transaction, SmtpDispatchLease.StateId, ct).ConfigureAwait(false);
        var current = await ReadAsync<ReportDelivery>(connection, transaction, expected.Id, ct).ConfigureAwait(false);
        if (state is null || state.Owner != owner || state.LeaseUntil <= now || current is null ||
            current.Status is not (DeliveryStatus.Queued or DeliveryStatus.Deferred or DeliveryStatus.Paused) || current.NextAttemptAt > now ||
            !NoticeRetryPolicy.HasSafeAttemptHistory(current) || current.SmtpAttemptCount == int.MaxValue || NoticeRetryPolicy.CycleAttemptCount(current) is not { } cycle || cycle >= maximumAttempts ||
            ModelJson.Change(current).Json != ModelJson.Change(expected).Json)
        {
            return null;
        }
        var batch = await ReadAsync<CleanupBatch>(connection, transaction, current.BatchId, ct).ConfigureAwait(false);
        var person = await ReadAsync<Person>(connection, transaction, current.PersonId, ct).ConfigureAwait(false);
        var cancellation = await ReadAsync<CleanupCancellation>(connection, transaction, current.BatchId, ct).ConfigureAwait(false);
        if (batch is null || person is null || batch.Status is not (BatchStatus.Notices or BatchStatus.Waiting) ||
            batch.Revision != current.BatchRevision || batch.CancellationRequestedAt is not null || cancellation?.Revision == batch.Revision ||
            !batch.NoticeRecipientIds.Contains(person.Id) || batch.DeleteAfter <= now ||
            person.IsSystemIdentity || person.MergedIntoId is not null || !person.ReportEnabled || !person.LibraryAccessConfirmed ||
            !NoticeTokens.Equal(current.NoticePreferenceFingerprint, NoticeTokens.Preferences(person)) ||
            !LibraryAccessRules.RequirementsAvailable(person, current.LibraryAccessRequirements, now))
        {
            return null;
        }
        if (current.CurrentNoticeScopeCapture is { } currentCapture &&
            (!CurrentNoticeScopeCaptureBinding.Valid(currentCapture, batch, person, now) ||
                await ReadAsync<CurrentNoticeScopeCaptureRevocation>(connection, transaction,
                    CurrentNoticeScopeCaptureBinding.RevocationId(currentCapture), ct).ConfigureAwait(false) is not null))
        {
            return null;
        }
        if (current.PublicNoticeGrantId is { } grantId)
        {
            var access = await SqlitePublicNoticeQueries.AccessAsync(connection, transaction, grantId, ct).ConfigureAwait(false);
            if (access is null || access.Grant.RecipientAcknowledgementId != current.RecipientAcknowledgementId ||
                access.Grant.RecipientAcknowledgementScope != current.RecipientAcknowledgementScope || !NoticeLinkLifetime.Active(access, now))
            {
                return null;
            }
        }
        var claimed = current with
        {
            Status = DeliveryStatus.Sending,
            SmtpClaimId = owner,
            SmtpAttemptCount = current.SmtpAttemptCount + 1,
            SmtpAttemptedAt = current.SmtpAttemptedAt ?? now,
            NextAttemptAt = null,
            SmtpStatusCode = null,
            SmtpFailureReason = null,
            Error = null
        };
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE documents SET json=$json,updated_at=$at WHERE type='ReportDelivery' AND id=$id";
        command.Parameters.AddWithValue("$json", ModelJson.Change(claimed).Json!);
        command.Parameters.AddWithValue("$at", now.ToUniversalTime().ToString("O"));
        command.Parameters.AddWithValue("$id", claimed.Id);
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        var audit = new AuditEntry
        {
            Id = Guid.NewGuid().ToString("N"),
            At = now,
            Actor = "notice-worker",
            Action = "notice.smtp.claimed",
            Detail = JsonSerializer.Serialize(new { DeliveryId = claimed.Id, claimed.BatchId, claimed.BatchRevision, claimed.PersonId, Attempt = claimed.SmtpAttemptCount, claimed.SmtpClaimId, claimed.SmtpCycleStartAttemptCount }, ModelJson.Options)
        };
        command.Parameters.Clear();
        command.CommandText = "INSERT INTO documents(type,id,json,updated_at) VALUES('AuditEntry',$id,$json,$at)";
        command.Parameters.AddWithValue("$id", audit.Id);
        command.Parameters.AddWithValue("$json", ModelJson.Change(audit).Json!);
        command.Parameters.AddWithValue("$at", now.ToUniversalTime().ToString("O"));
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        transaction.Commit();
        return claimed;
    }

    private static async Task<T?> ReadAsync<T>(SqliteConnection connection, SqliteTransaction transaction, string id, CancellationToken ct) where T : Entity =>
        (await ReportingDb.ReadAsync<T>(connection, transaction, "SELECT json FROM documents WHERE type=$type AND id=$id", ct,
            ("$type", typeof(T).Name), ("$id", id)).ConfigureAwait(false)).SingleOrDefault();

    /// <inheritdoc />
    public async Task<ReportDelivery[]> DueAsync(DateTimeOffset now, int limit, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, 100);
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly }.ToString());
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT json FROM documents
            WHERE type='ReportDelivery'
                AND json_extract(json,'$.status') IN ('queued','deferred','paused')
                AND coalesce(julianday(json_extract(json,'$.nextAttemptAt')),0)<=julianday($now)
            ORDER BY coalesce(julianday(json_extract(json,'$.nextAttemptAt')),0),id LIMIT $limit
            """;
        command.Parameters.AddWithValue("$now", now.ToUniversalTime().ToString("O"));
        command.Parameters.AddWithValue("$limit", limit);
        var result = new List<ReportDelivery>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            result.Add(JsonSerializer.Deserialize<ReportDelivery>(reader.GetString(0), ModelJson.Options)!);
        }
        return [.. result];
    }
}
