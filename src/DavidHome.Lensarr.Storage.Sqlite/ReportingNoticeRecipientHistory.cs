using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>Batched indexed absence proof for captured identities and aliases, including revoked capabilities and orphan durable claims.</summary>
internal static class ReportingNoticeRecipientHistory
{
    internal static async Task<HashSet<string>> ReadAsync(SqliteConnection connection, SqliteTransaction transaction,
        string batchId, string[] recipients, CancellationToken ct)
    {
        await using var command = ReportingDb.Command(connection, transaction, """
            WITH RECURSIVE aliases(captured,id) AS (
                SELECT value,value FROM json_each($ids)
                UNION SELECT a.captured,json_extract(p.json,'$.mergedIntoId') FROM aliases a JOIN documents p ON p.type='Person' AND p.id=a.id
                    WHERE json_extract(p.json,'$.mergedIntoId') IS NOT NULL
                UNION SELECT a.captured,p.id FROM aliases a JOIN documents p ON p.type='Person' AND json_extract(p.json,'$.mergedIntoId')=a.id
            )
            SELECT DISTINCT a.captured FROM aliases a WHERE
                EXISTS(SELECT 1 FROM documents d WHERE d.type='ReportDelivery' AND json_extract(d.json,'$.batchId')=$batch
                    AND json_extract(d.json,'$.personId')=a.id AND (
                        json_extract(d.json,'$.smtpAttemptCount') IS NULL OR json_extract(d.json,'$.smtpAttemptCount')<>0 OR coalesce(json_extract(d.json,'$.smtpCycleStartAttemptCount'),0)>0 OR
                        json_extract(d.json,'$.smtpAttemptedAt') IS NOT NULL OR json_extract(d.json,'$.smtpClaimId') IS NOT NULL OR
                        json_extract(d.json,'$.sentAt') IS NOT NULL OR json_extract(d.json,'$.publicNoticeGrantId') IS NOT NULL OR
                        json_extract(d.json,'$.recipientAcknowledgementId') IS NOT NULL OR json_extract(d.json,'$.currentNoticeScopeCapture') IS NOT NULL OR
                        json_extract(d.json,'$.status')<>'reviewRequired' OR
                        coalesce(length(json_extract(d.json,'$.noticeContentCiphertext')),0)>0 OR coalesce(length(json_extract(d.json,'$.html')),0)>0 OR
                        coalesce(length(json_extract(d.json,'$.subject')),0)>0 OR coalesce(length(json_extract(d.json,'$.recipient')),0)>0 OR
                        json_extract(d.json,'$.status') IN ('sending','accepted','uncertain') OR
                        EXISTS(SELECT 1 FROM documents claim WHERE claim.type='AuditEntry' AND json_extract(claim.json,'$.action')='notice.smtp.claimed'
                            AND json_extract(json_extract(claim.json,'$.detail'),'$.deliveryId')=d.id)))
                OR EXISTS(SELECT 1 FROM public_notice_grants WHERE batch=$batch AND person=a.id)
                OR EXISTS(SELECT 1 FROM documents claim WHERE claim.type='AuditEntry' AND json_extract(claim.json,'$.action')='notice.smtp.claimed'
                    AND json_extract(json_extract(claim.json,'$.detail'),'$.batchId')=$batch
                    AND json_extract(json_extract(claim.json,'$.detail'),'$.personId')=a.id)
            """, ("$batch", batchId), ("$ids", JsonSerializer.Serialize(recipients)));
        var result = new HashSet<string>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            result.Add(reader.GetString(0));
        }
        return result;
    }
}
