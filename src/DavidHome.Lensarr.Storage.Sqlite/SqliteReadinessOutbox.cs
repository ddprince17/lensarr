using System.Text.Json;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>Atomic optional-mail claims, bounded recovery and current recipient proofs without holding a connection during SMTP.</summary>
/// <param name="path">The canonical reporting database.</param>
public sealed class SqliteReadinessOutbox(string path) : IReadinessOutbox
{
    /// <inheritdoc />
    public async Task<CleanupReadyNotification[]> DueAsync(int limit, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, 100);
        await using var connection = await OpenAsync(true, ct).ConfigureAwait(false);
        return await ReportingDb.ReadAsync<CleanupReadyNotification>(connection, null,
            "SELECT json FROM documents WHERE type='CleanupReadyNotification' AND json_extract(json,'$.status')='queued' ORDER BY id LIMIT $limit", ct,
            ("$limit", limit)).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<CleanupReadyNotification?> TryClaimAsync(CleanupReadyNotification expected, CleanupBatch batch, AppSettings settings,
        string owner, DateTimeOffset now, CancellationToken ct)
    {
        await using var connection = await OpenAsync(false, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        var state = await ReadAsync<SmtpDispatchState>(connection, transaction, SmtpDispatchLease.StateId, ct).ConfigureAwait(false);
        var current = await ReadAsync<CleanupReadyNotification>(connection, transaction, expected.Id, ct).ConfigureAwait(false);
        var plan = await ReadAsync<CleanupBatch>(connection, transaction, expected.BatchId, ct).ConfigureAwait(false);
        var configuration = await ReadAsync<AppSettings>(connection, transaction, "settings", ct).ConfigureAwait(false) ?? new();
        var cancellation = await ReadAsync<CleanupCancellation>(connection, transaction, expected.BatchId, ct).ConfigureAwait(false);
        if (state is null || state.Owner != owner || state.LeaseUntil <= now || current is null || current.Status != DeliveryStatus.Queued ||
            ModelJson.Change(current).Json != ModelJson.Change(expected).Json || plan is null ||
            ModelJson.Change(plan).Json != ModelJson.Change(batch).Json || ModelJson.Change(configuration).Json != ModelJson.Change(settings).Json ||
            plan.Status != BatchStatus.Ready || plan.Revision != current.Revision || plan.CancellationRequestedAt is not null ||
            cancellation?.Revision == plan.Revision || plan.ReadyEmail != current.Recipient || !plan.NotifyByEmail ||
            string.IsNullOrWhiteSpace(configuration.Smtp.Host))
        {
            return null;
        }
        if (plan.NoticeRecipientIds.Length > 0)
        {
            // Traverse only captured identities and their canonical aliases. UNION terminates malformed cycles.
            var people = await ReportingDb.ReadAsync<Person>(connection, transaction, """
                WITH RECURSIVE ids(id) AS (
                    SELECT value FROM json_each($ids)
                    UNION SELECT json_extract(p.json,'$.mergedIntoId') FROM documents p JOIN ids ON p.id=ids.id
                        WHERE p.type='Person' AND json_extract(p.json,'$.mergedIntoId') IS NOT NULL
                    UNION SELECT p.id FROM documents p JOIN ids ON json_extract(p.json,'$.mergedIntoId')=ids.id WHERE p.type='Person')
                SELECT json FROM documents WHERE type='Person' AND id IN (SELECT id FROM ids)
                """, ct, ("$ids", JsonSerializer.Serialize(plan.NoticeRecipientIds))).ConfigureAwait(false);
            var ids = JsonSerializer.Serialize(people.Select(person => person.Id));
            var accounts = await ReportingDb.ReadAsync<ExternalUser>(connection, transaction, """
                SELECT json FROM documents WHERE type='ExternalUser' AND (
                    json_extract(json,'$.personId') IN (SELECT value FROM json_each($ids)) OR
                    json_extract(json,'$.systemProfileId') IN (SELECT value FROM json_each($ids)) OR
                    json_extract(json,'$.externalId')='0')
                """, ct, ("$ids", ids)).ConfigureAwait(false);
            var connections = await ReportingDb.ReadAsync<Connection>(connection, transaction,
                "SELECT json FROM documents WHERE type='Connection'", ct).ConfigureAwait(false);
            var deliveries = await ReportingDb.ReadAsync<ReportDelivery>(connection, transaction,
                "SELECT json FROM documents WHERE type='ReportDelivery' AND json_extract(json,'$.batchId')=$batch AND json_extract(json,'$.batchRevision')=$revision", ct,
                ("$batch", plan.Id), ("$revision", plan.Revision)).ConfigureAwait(false);
            var approvals = await ReportingNoticeAcknowledgements.ReadAsync(connection, transaction, plan, ct).ConfigureAwait(false);
            if (!NoticeRecipientSafety.ReadinessWithBindings(plan, connections, accounts, people, deliveries, approvals, now))
            {
                return null;
            }
        }
        var claimed = current with { Status = DeliveryStatus.Sending, SmtpClaimId = owner, SmtpAttemptedAt = now, Error = null };
        await WriteAsync(connection, transaction, claimed, ct).ConfigureAwait(false);
        await AuditAsync(connection, transaction, claimed, "readiness.smtp.claimed", now, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        transaction.Commit();
        return claimed;
    }

    /// <inheritdoc />
    public async Task<bool> CompleteAsync(CleanupReadyNotification expected, DeliveryStatus status, string? error, string owner, DateTimeOffset now, CancellationToken ct)
    {
        if (status is not (DeliveryStatus.Accepted or DeliveryStatus.Failed or DeliveryStatus.Uncertain))
        {
            throw new ArgumentOutOfRangeException(nameof(status));
        }
        await using var connection = await OpenAsync(false, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        var current = await ReadAsync<CleanupReadyNotification>(connection, transaction, expected.Id, ct).ConfigureAwait(false);
        if (current is null || current.Status != DeliveryStatus.Sending || current.SmtpClaimId != owner ||
            ModelJson.Change(current).Json != ModelJson.Change(expected).Json)
        {
            return false;
        }
        var outcome = current with { Status = status, SentAt = status == DeliveryStatus.Accepted ? now : null, Error = error };
        var plan = await ReadAsync<CleanupBatch>(connection, transaction, expected.BatchId, ct).ConfigureAwait(false);
        var cancellation = await ReadAsync<CleanupCancellation>(connection, transaction, expected.BatchId, ct).ConfigureAwait(false);
        var planStillCurrent = plan is not null && plan.Status == BatchStatus.Ready && plan.Revision == expected.Revision &&
            plan.CancellationRequestedAt is null && cancellation?.Revision != expected.Revision;
        // SMTP acceptance is a historical fact even if an in-flight plan is cancelled. Never overwrite that plan or its current authorization.
        await WriteAsync(connection, transaction, outcome, ct).ConfigureAwait(false);
        await WriteAsync(connection, transaction, new AuditEntry
        {
            Id = Guid.NewGuid().ToString("N"),
            At = now,
            Actor = "notice-worker",
            Action = "readiness.smtp." + status.ToString().ToLowerInvariant(),
            Detail = JsonSerializer.Serialize(new
            {
                NotificationId = outcome.Id,
                outcome.BatchId,
                CapturedRevision = outcome.Revision,
                CurrentRevision = plan?.Revision,
                CurrentPhase = plan?.Status,
                PlanStillCurrent = planStillCurrent
            }, ModelJson.Options)
        }, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        transaction.Commit();
        return true;
    }

    /// <inheritdoc />
    public async Task<int> RecoverExpiredAsync(DateTimeOffset now, CancellationToken ct)
    {
        await using var connection = await OpenAsync(false, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        var state = await ReadAsync<SmtpDispatchState>(connection, transaction, SmtpDispatchLease.StateId, ct).ConfigureAwait(false);
        var active = state?.LeaseUntil > now ? state.Owner : null;
        var abandoned = await ReportingDb.ReadAsync<CleanupReadyNotification>(connection, transaction, """
            SELECT json FROM documents WHERE type='CleanupReadyNotification' AND json_extract(json,'$.status')='sending'
                AND ($owner IS NULL OR json_extract(json,'$.smtpClaimId') IS NOT $owner) ORDER BY id LIMIT 100
            """, ct, ("$owner", active)).ConfigureAwait(false);
        foreach (var notification in abandoned)
        {
            var changed = notification with { Status = DeliveryStatus.Uncertain, Error = "Readiness submission was interrupted. Verify delivery before explicitly retrying; no automatic resend will occur." };
            await WriteAsync(connection, transaction, changed, ct).ConfigureAwait(false);
            await AuditAsync(connection, transaction, changed, "readiness.smtp.interrupted", now, ct).ConfigureAwait(false);
        }
        ct.ThrowIfCancellationRequested();
        transaction.Commit();
        return abandoned.Length;
    }

    private static Task AuditAsync(SqliteConnection connection, SqliteTransaction transaction, CleanupReadyNotification notification, string action, DateTimeOffset now, CancellationToken ct) =>
        WriteAsync(connection, transaction, new AuditEntry
        {
            Id = Guid.NewGuid().ToString("N"),
            At = now,
            Actor = "notice-worker",
            Action = action,
            Detail = JsonSerializer.Serialize(new { NotificationId = notification.Id, notification.BatchId, notification.Revision }, ModelJson.Options)
        }, ct);

    private static Task WriteAsync<T>(SqliteConnection connection, SqliteTransaction transaction, T entity, CancellationToken ct) where T : Entity =>
        ReportingDb.ExecuteAsync(connection, transaction, "INSERT INTO documents(type,id,json,updated_at) VALUES($type,$id,$json,$at) ON CONFLICT(type,id) DO UPDATE SET json=excluded.json,updated_at=excluded.updated_at", ct,
            ("$type", typeof(T).Name), ("$id", entity.Id), ("$json", ModelJson.Change(entity).Json), ("$at", DateTimeOffset.UtcNow.ToString("O")));

    private static async Task<T?> ReadAsync<T>(SqliteConnection connection, SqliteTransaction transaction, string id, CancellationToken ct) where T : Entity =>
        (await ReportingDb.ReadAsync<T>(connection, transaction, "SELECT json FROM documents WHERE type=$type AND id=$id", ct,
            ("$type", typeof(T).Name), ("$id", id)).ConfigureAwait(false)).SingleOrDefault();

    private async Task<SqliteConnection> OpenAsync(bool readOnly, CancellationToken ct)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWrite, DefaultTimeout = 5 }.ToString());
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
}
