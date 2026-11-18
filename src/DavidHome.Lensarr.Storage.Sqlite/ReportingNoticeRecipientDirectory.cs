using System.Text.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>One captured-recipient directory; summaries classify indexed facts and only the chosen page builds report detail.</summary>
internal static class ReportingNoticeRecipientDirectory
{
    private const string Listed = """
        WITH RECURSIVE aliases(captured,id) AS (
            SELECT value,value FROM json_each($recipients)
            UNION SELECT a.captured,json_extract(p.json,'$.mergedIntoId') FROM aliases a JOIN documents p ON p.type='Person' AND p.id=a.id
                WHERE json_extract(p.json,'$.mergedIntoId') IS NOT NULL
            UNION SELECT a.captured,p.id FROM aliases a JOIN documents p ON p.type='Person' AND json_extract(p.json,'$.mergedIntoId')=a.id
        ),
        envelopes AS MATERIALIZED (
            SELECT id,json,json_extract(json,'$.personId') person FROM documents
            WHERE type='ReportDelivery' AND json_extract(json,'$.batchId')=$batch
        ),
        listed AS MATERIALIZED (
            SELECT r.value id,p.json person_json,
                coalesce(nullif(json_extract(p.json,'$.name'),''),nullif(json_extract(d.json,'$.recipientName'),''),'Unavailable captured recipient') name,
                coalesce(lookup.search,'')||' '||notice_fold(coalesce(json_extract(p.json,'$.name'),'')||' '||coalesce(json_extract(p.json,'$.email'),'')||' '||coalesce(json_extract(d.json,'$.recipientName'),'')) search,
                notice_status(r.value,p.json,
                    EXISTS(SELECT 1 FROM aliases a JOIN documents u ON u.type='ExternalUser'
                        AND coalesce(json_extract(u.json,'$.systemProfileId'),nullif(json_extract(u.json,'$.personId'),''))=a.id
                        JOIN documents c ON c.type='Connection' AND c.id=json_extract(u.json,'$.connectionId')
                        WHERE a.captured=r.value AND json_extract(c.json,'$.kind')='tautulli' AND json_extract(u.json,'$.externalId')='0')
                    AND NOT EXISTS(SELECT 1 FROM aliases a JOIN documents u ON u.type='ExternalUser' AND json_extract(u.json,'$.personId')=a.id
                        LEFT JOIN documents c ON c.type='Connection' AND c.id=json_extract(u.json,'$.connectionId')
                        WHERE a.captured=r.value AND NOT(coalesce(json_extract(c.json,'$.kind'),'')='tautulli' AND json_extract(u.json,'$.externalId')='0')),
                    EXISTS(SELECT 1 FROM aliases a JOIN envelopes e ON e.person=a.id WHERE a.captured=r.value AND (
                        json_extract(e.json,'$.smtpAttemptCount') IS NULL OR json_extract(e.json,'$.smtpAttemptCount')<>0 OR coalesce(json_extract(e.json,'$.smtpCycleStartAttemptCount'),0)>0 OR
                        json_extract(e.json,'$.smtpAttemptedAt') IS NOT NULL OR json_extract(e.json,'$.smtpClaimId') IS NOT NULL OR
                        json_extract(e.json,'$.sentAt') IS NOT NULL OR json_extract(e.json,'$.publicNoticeGrantId') IS NOT NULL OR json_extract(e.json,'$.status') IN ('sending','accepted','uncertain') OR
                        EXISTS(SELECT 1 FROM documents audit WHERE audit.type='AuditEntry' AND json_extract(audit.json,'$.action')='notice.smtp.claimed'
                            AND json_extract(json_extract(audit.json,'$.detail'),'$.deliveryId')=e.id)))
                    OR EXISTS(SELECT 1 FROM aliases a JOIN public_notice_grants g ON g.person=a.id AND g.batch=$batch WHERE a.captured=r.value)
                    OR EXISTS(SELECT 1 FROM aliases alias JOIN documents audit ON audit.type='AuditEntry' AND json_extract(audit.json,'$.action')='notice.smtp.claimed'
                        AND json_extract(json_extract(audit.json,'$.detail'),'$.batchId')=$batch
                        AND json_extract(json_extract(audit.json,'$.detail'),'$.personId')=alias.id WHERE alias.captured=r.value),
                    json_remove(d.json,'$.html','$.subject','$.noticeContentCiphertext','$.smtpClaimId'),a.json,
                    EXISTS(SELECT 1 FROM documents revoked WHERE revoked.type='NoticeRecipientAcknowledgementRevocation' AND revoked.id=a.id),
                    EXISTS(SELECT 1 FROM documents revoked WHERE revoked.type='CurrentNoticeScopeCaptureRevocation'
                        AND json_extract(revoked.json,'$.batchId')=$batch AND json_extract(revoked.json,'$.revision')=$revision
                        AND json_extract(revoked.json,'$.personId')=r.value)) status
            FROM json_each($recipients) r
            LEFT JOIN documents p ON p.type='Person' AND p.id=r.value
            LEFT JOIN reporting_people lookup ON lookup.id=r.value
            LEFT JOIN documents d ON d.type='ReportDelivery' AND d.id=notice_delivery_id(r.value)
            LEFT JOIN documents a ON a.type='NoticeRecipientAcknowledgement' AND a.id=notice_ack_id(r.value)
        )
        """;

    internal static async Task<NoticeRecipientPage> ReadAsync(string connectionString, string batchId, ListingRequest request, DateTimeOffset now, CancellationToken ct)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await ReportingDb.ConfigureAsync(connection, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        var batch = await BatchAsync(connection, transaction, batchId, ct).ConfigureAwait(false);
        var inventory = await ReportingReports.InventoryAsync(connection, transaction, batch, ct, true).ConfigureAwait(false);
        Register(connection, batch, inventory, now);
        var cursor = new ListingCursor(request, "notice-recipient-status:" + batch.Id + ":" + batch.Revision, [new("id")], now);
        await using var command = ReportingDb.Command(connection, transaction, "");
        command.CommandText = Listed + $"""
            SELECT status,{cursor.Columns} FROM listed WHERE {cursor.Predicate(command)} AND
                ($search='' OR instr(search,$search)>0)
            ORDER BY {cursor.OrderBy} LIMIT $limit
            """;
        AddBatch(command, batch);
        cursor.AddPeriod(command, request);
        command.Parameters.AddWithValue("$search", request.Search?.Trim().ToUpperInvariant() ?? "");
        var page = await SqliteReportingQueries.PageAsync(command, request, cursor,
            reader => JsonSerializer.Deserialize<NoticeRecipientStatus>(reader.GetString(0), ModelJson.Options)!, ct).ConfigureAwait(false);
        var summary = await CountsAsync(connection, transaction, batch, ct).ConfigureAwait(false);
        var people = await ReportingDb.ReadAsync<Person>(connection, transaction, """
            SELECT json FROM documents WHERE type='Person' AND id IN (SELECT value FROM json_each($ids))
                AND json_extract(json,'$.mergedIntoId') IS NULL AND coalesce(json_extract(json,'$.isSystemIdentity'),0)=0
                AND json_extract(json,'$.reportEnabled')=1
            """, ct, ("$ids", JsonSerializer.Serialize(page.Items.Select(item => item.PersonId)))).ConfigureAwait(false);
        var built = await ReportingReports.BuildAsync(connection, transaction, batch, people, ct, inventory, now).ConfigureAwait(false);
        var reports = built.Reports.ToDictionary(report => report.PersonId, StringComparer.Ordinal);
        return new([.. page.Items.Select(item => reports.TryGetValue(item.PersonId, out var report)
            ? item with { Report = report, Artwork = ReportingReports.Artwork(report, batch, built.Snapshot, built.Impacts) } : item)],
            page.HasMore, page.NextCursor, page.PageSize, summary);
    }

    internal static async Task<NoticePreparationSummary> SummaryAsync(string connectionString, string batchId, DateTimeOffset now, CancellationToken ct)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await ReportingDb.ConfigureAsync(connection, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        var batch = await BatchAsync(connection, transaction, batchId, ct).ConfigureAwait(false);
        var inventory = await ReportingReports.InventoryAsync(connection, transaction, batch, ct, true).ConfigureAwait(false);
        Register(connection, batch, inventory, now);
        var summary = await CountsAsync(connection, transaction, batch, ct).ConfigureAwait(false);
        var blocker = batch.Status != BatchStatus.Notices || batch.NoticesCompletedAt is not null || batch.DeleteAfter is not null ||
            batch.CancellationRequestedAt is not null ? "This plan is not available for initial notice preparation. Review its current phase and deliveries." :
            !NoticeRecipientReviewProof.Matches(batch, inventory) ? "The exact frozen selection no longer matches. Review the cleanup plan; recipient review cannot change selected assets." : null;
        return new(batch.Revision, summary, blocker is null && summary.Eligible + summary.Excludable + summary.HeldReview + summary.HeldBlocked > 0, blocker);
    }

    private static void Register(SqliteConnection connection, CleanupBatch batch, LibrarySnapshot inventory, DateTimeOffset now)
    {
        var impacts = ReportService.SharedImpacts(batch, inventory);
        var selectionVerified = NoticeRecipientReviewProof.Matches(batch, inventory);
        var requirements = selectionVerified
            ? batch.Targets.Select(target => target.LibraryIds.Concat(impacts.GetValueOrDefault(target.ItemKey) ?? []).Distinct(StringComparer.Ordinal).ToArray()).ToArray()
            : Array.Empty<string[]>();
        var scopeHash = NoticeRecipientAcknowledgementBinding.Scope(batch, requirements);
        var selectionHash = NoticeRecipientAcknowledgementBinding.Scope(batch, []);
        connection.CreateFunction<string?, string>("notice_fold", value => value?.ToUpperInvariant() ?? "", isDeterministic: true);
        connection.CreateFunction<string, string>("notice_delivery_id", id => Identity.For(batch.Id,
            batch.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture), id), isDeterministic: true);
        connection.CreateFunction<string, string>("notice_ack_id", id => NoticeRecipientAcknowledgementBinding.Id(batch, id), isDeterministic: true);
        connection.CreateFunction<string, string?, bool, bool, string?, string?, bool, bool, string>("notice_status", (id, personJson, system, history, deliveryJson, approvalJson, revoked, currentCaptureRevoked) =>
        {
            var person = personJson is null ? null : JsonSerializer.Deserialize<Person>(personJson, ModelJson.Options);
            var delivery = deliveryJson is null ? null : JsonSerializer.Deserialize<ReportDelivery>(deliveryJson, ModelJson.Options);
            var approval = approvalJson is null ? null : JsonSerializer.Deserialize<NoticeRecipientAcknowledgement>(approvalJson, ModelJson.Options);
            var status = NoticeRecipientDisposition.Classify(batch, id, person, system, history, delivery, requirements, now, approval, revoked,
                scopeHash, selectionHash, allowCurrentCaptureCandidate: true, currentCaptureRevoked: currentCaptureRevoked);
            if (!selectionVerified)
            {
                status = status with { CanApprove = false, CanExclude = false, Action = "openCleanup" };
            }
            return JsonSerializer.Serialize(status, ModelJson.Options);
        }, isDeterministic: true);
    }

    private static async Task<NoticeRecipientSummary> CountsAsync(SqliteConnection connection, SqliteTransaction transaction, CleanupBatch batch, CancellationToken ct)
    {
        await using var command = ReportingDb.Command(connection, transaction, Listed + " SELECT json_extract(status,'$.disposition'),json_extract(status,'$.reason'),count(*),sum(CASE WHEN json_extract(status,'$.requiresReview')=1 THEN 1 ELSE 0 END) FROM listed GROUP BY 1,2");
        AddBatch(command, batch);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var notNotifiedReasons = new Dictionary<string, int>(StringComparer.Ordinal);
        var existingNeedsReview = 0;
        var persistedNotNotified = 0;
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var disposition = reader.GetString(0);
            var reason = reader.GetString(1);
            counts[disposition] = counts.GetValueOrDefault(disposition) + reader.GetInt32(2);
            if (disposition is "heldReview" or "heldBlocked" or "excludable" or "notNotified" ||
                disposition == "existing" && reason is "missingEmail" or "systemIdentity" or "administratorNoSend")
            {
                notNotifiedReasons[reason] = notNotifiedReasons.GetValueOrDefault(reason) + reader.GetInt32(2);
            }
            if (disposition == "existing" && reason is "missingEmail" or "systemIdentity" or "administratorNoSend")
            {
                persistedNotNotified += reader.GetInt32(2);
            }
            if (disposition == "existing")
            {
                existingNeedsReview += reader.GetInt32(3);
            }
        }
        return new(counts.Values.Sum(), counts.GetValueOrDefault("eligible"), counts.GetValueOrDefault("heldReview"),
            counts.GetValueOrDefault("heldBlocked"), counts.GetValueOrDefault("excludable"), counts.GetValueOrDefault("existing"))
        {
            ExistingNeedsReview = existingNeedsReview,
            PersistedNotNotified = counts.GetValueOrDefault("notNotified") + persistedNotNotified,
            NotNotifiedReasons = notNotifiedReasons
        };
    }

    private static void AddBatch(SqliteCommand command, CleanupBatch batch)
    {
        command.Parameters.AddWithValue("$batch", batch.Id);
        command.Parameters.AddWithValue("$revision", batch.Revision);
        command.Parameters.AddWithValue("$recipients", JsonSerializer.Serialize(batch.NoticeRecipientIds));
    }

    private static async Task<CleanupBatch> BatchAsync(SqliteConnection connection, SqliteTransaction transaction, string batchId, CancellationToken ct)
    {
        var batch = (await ReportingDb.ReadAsync<CleanupBatch>(connection, transaction, "SELECT json FROM documents WHERE type='CleanupBatch' AND id=$id", ct,
            ("$id", batchId)).ConfigureAwait(false)).SingleOrDefault() ?? throw new ReportingException("Cleanup plan not found.", 404);
        if (batch.NoticeRecipientIds.Distinct(StringComparer.Ordinal).Count() != batch.NoticeRecipientIds.Length)
        {
            throw NoticePreparationErrors.Create("The captured recipient list is ambiguous. Review this cleanup plan; no recipients were added or removed.",
                new(NoticePreparationKind.PreparationConflict, NoticePreparationReason.PlanChanged, null, NoticePreparationAction.OpenCleanup));
        }
        var cancellation = (await ReportingDb.ReadAsync<CleanupCancellation>(connection, transaction,
            "SELECT json FROM documents WHERE type='CleanupCancellation' AND id=$id", ct, ("$id", batchId)).ConfigureAwait(false)).SingleOrDefault();
        return cancellation?.Revision == batch.Revision ? batch with { CancellationRequestedAt = cancellation.RequestedAt } : batch;
    }
}
