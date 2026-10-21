using System.Text.Json;
using DavidHome.MediaLibrary.Reporting.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.MediaLibrary.Reporting.Storage.Sqlite;

internal static class ReportingSyncHistory
{
    internal static async Task<CursorPage<SyncRun>> ReadAsync(string connectionString, string? connectionId, SyncRunStatus? status,
        ListingRequest request, DateTimeOffset notBefore, CancellationToken ct)
    {
        var cursor = new ListingCursor(request, $"sync:{connectionId}:{status}", [new("julianday(json_extract(json,'$.queuedAt'))", true), new("id")]);
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await ReportingDb.ConfigureAsync(connection, ct).ConfigureAwait(false);
        await using var command = ReportingDb.Command(connection, null, "");
        command.CommandText = $"""
            SELECT json_remove(json,'$.titles','$.people','$.technicalDetails') summary,{cursor.Columns} FROM documents WHERE type='SyncRun'
              AND julianday(json_extract(json,'$.queuedAt')) >= $after AND {cursor.Predicate(command)}
              AND ($connection IS NULL OR json_extract(json,'$.connectionId')=$connection)
              AND ($status IS NULL OR json_extract(json,'$.status')=$status)
            ORDER BY {cursor.OrderBy} LIMIT $limit
            """;
        cursor.AddPeriod(command, request);
        command.Parameters.AddWithValue("$after", ReportingDb.Date(notBefore));
        command.Parameters.AddWithValue("$connection", (object?)connectionId ?? DBNull.Value);
        command.Parameters.AddWithValue("$status", status.HasValue ? JsonNamingPolicy.CamelCase.ConvertName(status.Value.ToString()) : DBNull.Value);
        return await SqliteReportingQueries.PageAsync(command, request, cursor,
            reader => JsonSerializer.Deserialize<SyncRun>((string)reader["summary"], ModelJson.Options)!, ct).ConfigureAwait(false);
    }
}
