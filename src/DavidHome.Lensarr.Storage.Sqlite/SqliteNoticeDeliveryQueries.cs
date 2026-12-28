using System.Globalization;
using System.Text.Json;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>One coherent, compact acceptance page with joined names and purpose-bound current retry hints.</summary>
/// <param name="path">The canonical reporting database.</param>
public sealed class SqliteNoticeDeliveryQueries(string path) : INoticeDeliveryQueries
{
    /// <inheritdoc />
    public async Task<NoticeDeliveryPage> ReadAsync(string? batchId, ListingRequest request, int maximumAttempts, DateTimeOffset now, CancellationToken ct)
    {
        if (batchId?.Length > 300)
        {
            throw new ReportingException("Choose a valid plan.");
        }
        var cursor = new ListingCursor(request, "notice-deliveries:" + batchId,
            [new("created_at", true), new("id")], now);
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, DefaultTimeout = 5 }.ToString());
        await connection.OpenAsync(ct).ConfigureAwait(false);
        connection.CreateFunction<string?, string?>("notice_mailbox", PersonEmail.Normalize, isDeterministic: true);
        connection.CreateFunction<string?, string>("notice_fold", value => value?.ToUpperInvariant() ?? "", isDeterministic: true);
        await using var transaction = connection.BeginTransaction(deferred: true);
        var smtp = (await ReportingDb.ReadAsync<SmtpDispatchState>(connection, transaction,
            "SELECT json FROM documents WHERE type='SmtpDispatchState' AND id=$id", ct, ("$id", SmtpDispatchLease.StateId)).ConfigureAwait(false)).SingleOrDefault();
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        var scope = batchId is null ? "" : "AND json_extract(d.json,'$.batchId')=$batch AND json_extract(d.json,'$.batchRevision')=json_extract(b.json,'$.revision')";
        command.CommandText = $"""
            SELECT json AS document,batch_json,person_json,grant_json,grant_revoked,grant_deadline,has_message,ack_json,ack_revoked,ack_plan,current_scope_revoked,{cursor.Columns}
            FROM (
                SELECT d.id,julianday(json_extract(d.json,'$.createdAt')) AS created_at,json_set(json_remove(d.json,'$.html','$.subject','$.noticeContentCiphertext','$.smtpClaimId'),
                    '$.recipientName',coalesce(CASE WHEN json_extract(p.json,'$.mergedIntoId') IS NULL THEN nullif(json_extract(p.json,'$.name'),'') END,
                        nullif(json_extract(d.json,'$.recipientName'),''),nullif(json_extract(p.json,'$.name'),''),'Former recipient'),
                    '$.recipient',CASE WHEN json_extract(d.json,'$.status')='excluded' AND json_extract(d.json,'$.exclusionReason')='administratorDecision'
                        THEN coalesce(nullif(json_extract(d.json,'$.recipient'),''),CASE WHEN notice_mailbox(json_extract(p.json,'$.email')) IS NOT NULL
                            THEN json_extract(p.json,'$.email') END,'') ELSE coalesce(json_extract(d.json,'$.recipient'),'') END) AS json,
                    p.json AS person_json,json_remove(g.json,'$.keepItemProofs') AS grant_json,a.json AS ack_json,
                    EXISTS(SELECT 1 FROM documents r WHERE r.type='NoticeRecipientAcknowledgementRevocation' AND r.id=a.id) AS ack_revoked,
                    CASE WHEN a.id IS NOT NULL THEN b.json ELSE NULL END AS ack_plan,
                    coalesce(t.revoked,1) AS grant_revoked,t.deadline AS grant_deadline,
                    coalesce(length(json_extract(d.json,'$.noticeContentCiphertext')),0)>0 AS has_message,
                    EXISTS(SELECT 1 FROM documents current_scope_revocation WHERE current_scope_revocation.type='CurrentNoticeScopeCaptureRevocation'
                        AND json_extract(current_scope_revocation.json,'$.batchId')=json_extract(d.json,'$.currentNoticeScopeCapture.batchId')
                        AND json_extract(current_scope_revocation.json,'$.revision')=json_extract(d.json,'$.currentNoticeScopeCapture.revision')
                        AND json_extract(current_scope_revocation.json,'$.personId')=json_extract(d.json,'$.currentNoticeScopeCapture.personId')) AS current_scope_revoked,
                    CASE WHEN b.id IS NULL THEN NULL ELSE json_object(
                        'id',b.id,'status',json_extract(b.json,'$.status'),'revision',json_extract(b.json,'$.revision'),
                        'noticesStartedAt',json_extract(b.json,'$.noticesStartedAt'),'noticesCompletedAt',json_extract(b.json,'$.noticesCompletedAt'),
                        'deleteAfter',json_extract(b.json,'$.deleteAfter'),'noticeDays',json_extract(b.json,'$.noticeDays'),
                        'cancellationRequestedAt',coalesce(json_extract(c.json,'$.requestedAt'),json_extract(b.json,'$.cancellationRequestedAt')),
                        'noticeRecipientIds',json(CASE WHEN EXISTS(SELECT 1 FROM json_each(b.json,'$.noticeRecipientIds') r WHERE r.value=json_extract(d.json,'$.personId'))
                            THEN json_array(json_extract(d.json,'$.personId')) ELSE '[]' END),
                        'targets',json(json_extract(b.json,'$.targets'))) END AS batch_json
                FROM documents d
                LEFT JOIN documents b ON b.type='CleanupBatch' AND b.id=json_extract(d.json,'$.batchId')
                LEFT JOIN documents p ON p.type='Person' AND p.id=json_extract(d.json,'$.personId')
                LEFT JOIN documents g ON g.type='PublicNoticeGrant' AND g.id=json_extract(d.json,'$.publicNoticeGrantId')
                LEFT JOIN public_notice_grants t ON t.id=g.id
                LEFT JOIN documents a ON a.type='NoticeRecipientAcknowledgement' AND a.id=json_extract(d.json,'$.recipientAcknowledgementId')
                LEFT JOIN documents c ON c.type='CleanupCancellation' AND c.id=b.id AND json_extract(c.json,'$.revision')=json_extract(b.json,'$.revision')
                WHERE d.type='ReportDelivery' {scope}
            ) listed
            WHERE {cursor.Predicate(command)} AND ($status IS NULL OR json_extract(json,'$.status')=$status)
                AND ($search='' OR instr(notice_fold(coalesce(json_extract(json,'$.recipientName'),'')||' '||coalesce(json_extract(json,'$.recipient'),'')||' '||coalesce(json_extract(json,'$.status'),'')),$search)>0)
            ORDER BY {cursor.OrderBy} LIMIT $limit
            """;
        cursor.AddPeriod(command, request);
        command.Parameters.AddWithValue("$batch", (object?)batchId ?? DBNull.Value);
        command.Parameters.AddWithValue("$status", request.Activity == "all" ? DBNull.Value : request.Activity);
        command.Parameters.AddWithValue("$search", request.Search?.Trim().ToUpperInvariant() ?? "");
        var page = await SqliteReportingQueries.PageAsync(command, request, cursor, reader => Map(reader, maximumAttempts, now, smtp?.NextStartAt), ct).ConfigureAwait(false);
        var summary = batchId is null ? null : await SummaryAsync(connection, transaction, batchId, ct).ConfigureAwait(false);
        if (summary is not null)
        {
            summary = summary with { SmtpBusy = smtp is { Owner.Length: > 0 } && smtp.LeaseUntil > now, GlobalNextStartAt = smtp?.NextStartAt > now ? smtp.NextStartAt : null };
        }
        return new(page.Items, page.HasMore, page.NextCursor, page.PageSize, summary);
    }

    private static NoticeDeliveryRow Map(SqliteDataReader reader, int maximumAttempts, DateTimeOffset now, DateTimeOffset? smtpAvailableAt)
    {
        var delivery = Read<ReportDelivery>(reader, "document")!;
        var batch = Read<CleanupBatch>(reader, "batch_json");
        var person = Read<Person>(reader, "person_json");
        var grant = Read<PublicNoticeGrant>(reader, "grant_json");
        var acknowledgement = Read<NoticeRecipientAcknowledgement>(reader, "ack_json");
        var acknowledgementPlan = Read<CleanupBatch>(reader, "ack_plan");
        var acknowledgementRevoked = reader.GetBoolean(reader.GetOrdinal("ack_revoked"));
        var acknowledged = batch is not null && person is not null && delivery.RecipientAcknowledgementId is not null &&
            acknowledgement?.Id == delivery.RecipientAcknowledgementId && NoticeRecipientAcknowledgementBinding.Valid(acknowledgement,
                acknowledgementRevoked, acknowledgementPlan ?? batch, person, delivery.RecipientAcknowledgementScope ?? "", now);
        var currentScope = batch is not null && person is not null && delivery.RecipientAcknowledgementId is null &&
            CurrentNoticeScopeCaptureBinding.Valid(delivery.CurrentNoticeScopeCapture, batch, person, now);
        var blocker = NoticeRetryRules.Blocker(delivery, batch, now, reader.GetBoolean(reader.GetOrdinal("has_message")), smtpAvailableAt);
        if (blocker is null && reader.GetBoolean(reader.GetOrdinal("current_scope_revoked")))
        {
            blocker = "authorizationChanged";
        }
        if (blocker is null && (person is null || person.MergedIntoId is not null || person.IsSystemIdentity ||
            delivery.RecipientAcknowledgementId is not null && !acknowledged ||
            !acknowledged && !currentScope && (person.LibraryAccessInvalidatedAt >= batch!.NoticesStartedAt || person.SystemIdentityInvalidatedAt >= batch.NoticesStartedAt) ||
            !PersonEmail.SameMailbox(person.Email, delivery.Recipient) || !NoticeTokens.Equal(delivery.NoticePreferenceFingerprint, NoticeTokens.Preferences(person)) ||
            !LibraryAccessRules.RequirementsAvailable(person, delivery.LibraryAccessRequirements, now)))
        {
            blocker = "authorizationChanged";
        }
        if (blocker is null && delivery.PublicNoticeGrantId is not null)
        {
            var deadlineOrdinal = reader.GetOrdinal("grant_deadline");
            var deadline = reader.IsDBNull(deadlineOrdinal) ? (DateTimeOffset?)null : DateTimeOffset.Parse(reader.GetString(deadlineOrdinal), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
            if (grant is null || grant.RecipientAcknowledgementId != delivery.RecipientAcknowledgementId ||
                grant.RecipientAcknowledgementScope != delivery.RecipientAcknowledgementScope ||
                !CurrentNoticeScopeCaptureBinding.Same(grant.CurrentNoticeScopeCapture, delivery.CurrentNoticeScopeCapture) ||
                !NoticeLinkLifetime.Active(new(grant, person!, batch!.Status, batch.Revision, batch.NoticesStartedAt,
                    batch.NoticesCompletedAt, batch.DeleteAfter, batch.NoticeDays, batch.NoticeRecipientIds.Contains(delivery.PersonId),
                    batch.CancellationRequestedAt is not null, reader.GetBoolean(reader.GetOrdinal("grant_revoked")), deadline,
                    acknowledgement, acknowledgementRevoked)
                { AcknowledgedPlan = acknowledgementPlan ?? batch }, now))
            {
                blocker = "capabilityUnavailable";
            }
        }
        return new()
        {
            Id = delivery.Id,
            BatchId = delivery.BatchId,
            BatchRevision = delivery.BatchRevision,
            RecipientName = delivery.RecipientName,
            Recipient = delivery.Recipient,
            Status = delivery.Status,
            CreatedAt = delivery.CreatedAt,
            SentAt = delivery.SentAt,
            Error = delivery.Error,
            ExclusionReason = delivery.ExclusionReason,
            ExcludedAt = delivery.ExcludedAt,
            SmtpAttemptCount = delivery.SmtpAttemptCount,
            AutomaticAttemptCount = NoticeRetryPolicy.CycleAttemptCount(delivery),
            AutomaticAttemptLimit = maximumAttempts,
            NextAttemptAt = delivery.NextAttemptAt,
            SmtpStatusCode = delivery.SmtpStatusCode,
            SmtpFailureReason = delivery.SmtpFailureReason,
            CanRetry = blocker is null,
            RetryBlocker = blocker,
            RetryMessage = blocker is null ? null : NoticeRetryRules.Message(blocker)
        };
    }

    private static T? Read<T>(SqliteDataReader reader, string column) where T : class => reader.IsDBNull(reader.GetOrdinal(column))
        ? null : JsonSerializer.Deserialize<T>(reader.GetString(reader.GetOrdinal(column)), ModelJson.Options);

    private static async Task<NoticeDeliverySummary?> SummaryAsync(SqliteConnection connection, SqliteTransaction transaction, string batchId, CancellationToken ct)
    {
        var rows = await ReportingDb.ReadAsync<NoticeDeliverySummary>(connection, transaction, """
            SELECT json_object('batchId',b.id,'revision',json_extract(b.json,'$.revision'),
                'phase',CASE WHEN c.id IS NOT NULL THEN 'cancelled' ELSE json_extract(b.json,'$.status') END,
                'deleteAfter',json_extract(b.json,'$.deleteAfter'),'total',count(d.id),
                'queued',coalesce(sum(json_extract(d.json,'$.status')='queued'),0),'sending',coalesce(sum(json_extract(d.json,'$.status')='sending'),0),
                'accepted',coalesce(sum(json_extract(d.json,'$.status')='accepted'),0),'failed',coalesce(sum(json_extract(d.json,'$.status')='failed'),0),
                'deferred',coalesce(sum(json_extract(d.json,'$.status')='deferred'),0),'paused',coalesce(sum(json_extract(d.json,'$.status')='paused'),0),
                'uncertain',coalesce(sum(json_extract(d.json,'$.status')='uncertain'),0),'excluded',coalesce(sum(json_extract(d.json,'$.status')='excluded'),0))
            FROM documents b LEFT JOIN documents d ON d.type='ReportDelivery' AND json_extract(d.json,'$.batchId')=b.id
                AND json_extract(d.json,'$.batchRevision')=json_extract(b.json,'$.revision')
            LEFT JOIN documents c ON c.type='CleanupCancellation' AND c.id=b.id AND json_extract(c.json,'$.revision')=json_extract(b.json,'$.revision')
            WHERE b.type='CleanupBatch' AND b.id=$batch GROUP BY b.id
            """, ct, ("$batch", batchId)).ConfigureAwait(false);
        return rows.SingleOrDefault();
    }
}
