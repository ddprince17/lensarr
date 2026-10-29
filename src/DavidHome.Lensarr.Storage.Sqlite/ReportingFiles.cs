using System.Text.Json;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

internal static class ReportingFiles
{
    private const string InventoryFrom = """
        FROM reporting_items i JOIN documents s ON s.type='SourceItem' AND s.id=i.id,
        json_each(s.json,'$.files') f JOIN reporting_titles t ON t.id=i.title
        WHERE i.title=$title AND i.connection=$connection AND json_extract(s.json,'$.available')=1
        AND EXISTS(SELECT 1 FROM json_each(t.json,'$.sources') root WHERE json_extract(root.value,'$.connectionId')=$connection AND
          (json_extract(s.json,'$.kind')='movie' AND json_extract(root.value,'$.id')=s.id OR
            json_extract(s.json,'$.kind')='episode' AND json_extract(root.value,'$.externalId')=json_extract(s.json,'$.seriesExternalId')))
        """;

    internal static async Task<CursorPage<MediaFile>> ReadAsync(string connectionString, string key, string connectionId, ListingRequest request, CancellationToken ct)
    {
        var cursor = new ListingCursor(request, $"files:{key}:{connectionId}", [new("source"), new("file_index")]);
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await ReportingDb.ConfigureAsync(connection, ct).ConfigureAwait(false);
        await using var command = ReportingDb.Command(connection, null, "");
        command.CommandText = """
            WITH inventory AS (
              SELECT s.id source,CAST(f.key AS INTEGER) file_index,f.value json
            """ + " " + InventoryFrom + $" ) SELECT *,{cursor.Columns} FROM inventory WHERE {cursor.Predicate(command)} ORDER BY {cursor.OrderBy} LIMIT $limit";
        cursor.AddPeriod(command, request);
        command.Parameters.AddWithValue("$title", key);
        command.Parameters.AddWithValue("$connection", connectionId);
        return await SqliteReportingQueries.PageAsync(command, request, cursor,
            reader => JsonSerializer.Deserialize<MediaFile>((string)reader["json"], ModelJson.Options)!, ct).ConfigureAwait(false);
    }

    internal static async Task<SourceItem[]> PreviewAsync(SqliteConnection connection, SqliteTransaction transaction, string key, string connectionId, CancellationToken ct)
    {
        await using var command = ReportingDb.Command(connection, transaction,
            "SELECT s.id,json_remove(s.json,'$.files'),f.value " + InventoryFrom + " ORDER BY i.id,CAST(f.key AS INTEGER) LIMIT 250",
            ("$title", key), ("$connection", connectionId));
        var leaves = new Dictionary<string, (SourceItem Source, List<MediaFile> Files)>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var id = reader.GetString(0);
            if (!leaves.TryGetValue(id, out var entry))
            {
                entry = (JsonSerializer.Deserialize<SourceItem>(reader.GetString(1), ModelJson.Options)!, []);
                leaves.Add(id, entry);
            }
            entry.Files.Add(JsonSerializer.Deserialize<MediaFile>(reader.GetString(2), ModelJson.Options)!);
        }
        return [.. leaves.Values.Select(entry => entry.Source with { Files = [.. entry.Files] })];
    }
}
