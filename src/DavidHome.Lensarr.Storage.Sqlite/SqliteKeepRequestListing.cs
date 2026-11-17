using System.Text.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>Keyset keep rows with joined labels and current decision-policy metadata.</summary>
/// <param name="path">The reporting database.</param>
/// <param name="clock">The authoritative eligibility clock.</param>
internal sealed class SqliteKeepRequestListing(string path, TimeProvider clock)
{
    internal async Task<CursorPage<KeepRequestRow>> ListAsync(ListingRequest request, string? personId, bool administrator, CancellationToken ct)
    {
        var cursor = new ListingCursor(request, "keep-requests:" + personId + ":" + administrator,
            [new("julianday(json_extract(json,'$.createdAt'))", true), new("id")], clock.GetUtcNow());
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly }.ToString());
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT json AS document,batch_json,person_json,owned_json,execution_recorded,{cursor.Columns}
            FROM (
                SELECT k.id,k.json,p.json AS person_json,o.json AS owned_json,
                    CASE WHEN b.id IS NULL THEN NULL ELSE json_object(
                        'id',b.id,'status',json_extract(b.json,'$.status'),'revision',json_extract(b.json,'$.revision'),
                        'noticesStartedAt',json_extract(b.json,'$.noticesStartedAt'),'noticesCompletedAt',json_extract(b.json,'$.noticesCompletedAt'),
                        'deleteAfter',json_extract(b.json,'$.deleteAfter'),'noticeDays',json_extract(b.json,'$.noticeDays'),
                        'executionConfirmedAt',json_extract(b.json,'$.executionConfirmedAt'),'executionReviewId',json_extract(b.json,'$.executionReviewId'),
                        'cancellationRequestedAt',coalesce(json_extract(c.json,'$.requestedAt'),json_extract(b.json,'$.cancellationRequestedAt')),
                        'targets',json((SELECT json_group_array(json(t.value)) FROM json_each(b.json,'$.targets') t
                            WHERE json_extract(t.value,'$.itemKey')=json_extract(k.json,'$.itemKey')))) END AS batch_json,
                    EXISTS(SELECT 1 FROM json_each(b.json,'$.targets') t WHERE json_extract(t.value,'$.status')<>'pending') AS execution_recorded
                FROM documents k LEFT JOIN documents b ON b.type='CleanupBatch' AND b.id=json_extract(k.json,'$.batchId')
                LEFT JOIN documents p ON p.type='Person' AND p.id=json_extract(k.json,'$.personId')
                LEFT JOIN documents o ON o.type='Protection' AND o.id=json_extract(k.json,'$.decisionProtectionId')
                LEFT JOIN documents c ON c.type='CleanupCancellation' AND c.id=b.id AND json_extract(c.json,'$.revision')=json_extract(b.json,'$.revision')
                WHERE k.type='KeepRequest'
            ) listed
            WHERE {cursor.Predicate(command)} AND ($person IS NULL OR json_extract(json,'$.personId')=$person)
                AND ($status IS NULL OR json_extract(json,'$.status')=$status)
                AND ($search='' OR instr(upper(coalesce(json_extract(person_json,'$.name'),'')||' '||
                    coalesce(json_extract(json,'$.capturedPersonName'),'')||' '||coalesce(json_extract(json,'$.reason'),'')||' '||
                    coalesce(json_extract(json,'$.status'),'')||' '||coalesce(json_extract(batch_json,'$.targets[0].title'),json_extract(json,'$.capturedItemTitle'),'')),$search)>0)
            ORDER BY {cursor.OrderBy} LIMIT $limit
            """;
        cursor.AddPeriod(command, request);
        command.Parameters.AddWithValue("$person", (object?)personId ?? DBNull.Value);
        command.Parameters.AddWithValue("$status", request.Activity == "all" ? DBNull.Value : request.Activity);
        command.Parameters.AddWithValue("$search", request.Search?.Trim().ToUpperInvariant() ?? "");
        return await SqliteReportingQueries.PageAsync(command, request, cursor, reader => KeepDecisionRules.Row(
            JsonSerializer.Deserialize<KeepRequest>(reader.GetString(reader.GetOrdinal("document")), ModelJson.Options)!,
            Read<CleanupBatch>(reader, "batch_json"), Read<Person>(reader, "person_json"), Read<Protection>(reader, "owned_json"),
            clock.GetUtcNow(), administrator, reader.GetBoolean(reader.GetOrdinal("execution_recorded"))), ct).ConfigureAwait(false);
    }

    private static T? Read<T>(SqliteDataReader reader, string column) where T : class => reader.IsDBNull(reader.GetOrdinal(column))
        ? null : JsonSerializer.Deserialize<T>(reader.GetString(reader.GetOrdinal(column)), ModelJson.Options);
}
