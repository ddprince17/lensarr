using System.Text.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>Reads only exact captured approval slots and their durable revocations in the caller's snapshot.</summary>
internal static class ReportingNoticeAcknowledgements
{
    internal static async Task<NoticeRecipientAcknowledgements> ReadAsync(SqliteConnection connection, SqliteTransaction transaction,
        CleanupBatch batch, CancellationToken ct)
    {
        var ids = JsonSerializer.Serialize(batch.NoticeRecipientIds.Select(id => NoticeRecipientAcknowledgementBinding.Id(batch, id)));
        var approvals = await ReportingDb.ReadAsync<NoticeRecipientAcknowledgement>(connection, transaction,
            "SELECT json FROM documents WHERE type='NoticeRecipientAcknowledgement' AND id IN (SELECT value FROM json_each($ids))", ct,
            ("$ids", ids)).ConfigureAwait(false);
        var revoked = await ReportingDb.ReadAsync<NoticeRecipientAcknowledgementRevocation>(connection, transaction,
            "SELECT json FROM documents WHERE type='NoticeRecipientAcknowledgementRevocation' AND id IN (SELECT value FROM json_each($ids))", ct,
            ("$ids", ids)).ConfigureAwait(false);
        return new(approvals, revoked.Select(row => row.Id).ToArray());
    }

    internal static async Task<IReadOnlySet<string>> ReadScopeRevocationsAsync(SqliteConnection connection, SqliteTransaction transaction,
        ReportDelivery[] deliveries, CancellationToken ct)
    {
        var captures = deliveries.Select(delivery => delivery.CurrentNoticeScopeCapture).OfType<CurrentNoticeScopeCapture>()
            .Select(CurrentNoticeScopeCaptureBinding.RevocationId).ToArray();
        var revoked = await ReportingDb.ReadAsync<CurrentNoticeScopeCaptureRevocation>(connection, transaction,
            "SELECT json FROM documents WHERE type='CurrentNoticeScopeCaptureRevocation' AND id IN (SELECT value FROM json_each($ids))",
            ct, ("$ids", JsonSerializer.Serialize(captures))).ConfigureAwait(false);
        return revoked.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
    }
}
