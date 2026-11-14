using System.Globalization;
using System.Text.Json;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>Parameterized, paginated SQLite queries and retention for import diagnostics.</summary>
public sealed class SqliteSyncHistoryStore : ISyncHistoryStore
{
    private readonly string _connectionString;

    /// <summary>Creates the history query service for the shared application database.</summary>
    /// <param name="path">The same database path used by the document store.</param>
    public SqliteSyncHistoryStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            DefaultTimeout = 30
        }.ToString();
    }

    /// <inheritdoc />
    public async Task<PagedResult<SyncRun>> ReadPageAsync(string? connectionId, SyncRunStatus? status, int page, int pageSize, DateTimeOffset notBefore, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pageSize, 100);
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await ReportingDb.ConfigureAsync(connection, ct).ConfigureAwait(false);
        const string filter = "type='SyncRun' AND julianday(json_extract(json, '$.queuedAt')) >= julianday($after) " +
            "AND ($connection IS NULL OR json_extract(json, '$.connectionId')=$connection) " +
            "AND ($status IS NULL OR json_extract(json, '$.status')=$status)";
        await using var count = connection.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM documents WHERE " + filter;
        Parameters(count, connectionId, status, notBefore);
        var total = Convert.ToInt32(await count.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT json_remove(json,'$.technicalDetails') FROM documents WHERE " + filter +
            " ORDER BY json_extract(json, '$.queuedAt') DESC, id DESC LIMIT $limit OFFSET $offset";
        Parameters(command, connectionId, status, notBefore);
        command.Parameters.AddWithValue("$limit", pageSize);
        command.Parameters.AddWithValue("$offset", checked((page - 1) * pageSize));
        return new PagedResult<SyncRun>(await ReadAsync(command, ct).ConfigureAwait(false), total, page, pageSize);
    }

    /// <inheritdoc />
    public async Task<SyncRun[]> LatestAsync(DateTimeOffset notBefore, CancellationToken ct)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await ReportingDb.ConfigureAsync(connection, ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT json_remove(json,'$.technicalDetails') FROM (
                SELECT json, ROW_NUMBER() OVER (
                    PARTITION BY json_extract(json, '$.connectionId')
                    ORDER BY json_extract(json, '$.queuedAt') DESC, id DESC) AS position
                FROM documents WHERE type='SyncRun'
                    AND julianday(json_extract(json, '$.queuedAt')) >= julianday($after)
            ) WHERE position=1
            """;
        command.Parameters.AddWithValue("$after", notBefore.ToString("O", CultureInfo.InvariantCulture));
        return await ReadAsync(command, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<SyncRun[]> UnfinishedAsync(CancellationToken ct)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await ReportingDb.ConfigureAsync(connection, ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT json FROM documents WHERE type='SyncRun' AND (
              json_extract(json,'$.status') IN ('queued','running') OR
              (json_extract(json,'$.status')='succeeded' AND json_extract(json,'$.reportingReady')=0))
            """;
        return await ReadAsync(command, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<int> PruneAsync(DateTimeOffset before, CancellationToken ct)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await ReportingDb.ConfigureAsync(connection, ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM documents WHERE type='SyncRun' AND julianday(json_extract(json, '$.queuedAt')) < julianday($before)";
        command.Parameters.AddWithValue("$before", before.ToString("O", CultureInfo.InvariantCulture));
        return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static void Parameters(SqliteCommand command, string? connectionId, SyncRunStatus? status, DateTimeOffset notBefore)
    {
        command.Parameters.AddWithValue("$after", notBefore.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$connection", (object?)connectionId ?? DBNull.Value);
        command.Parameters.AddWithValue("$status", status.HasValue ? JsonNamingPolicy.CamelCase.ConvertName(status.Value.ToString()) : DBNull.Value);
    }

    private static async Task<SyncRun[]> ReadAsync(SqliteCommand command, CancellationToken ct)
    {
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var results = new List<SyncRun>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            results.Add(JsonSerializer.Deserialize<SyncRun>(reader.GetString(0), ModelJson.Options)!);
        }
        return [.. results];
    }
}
