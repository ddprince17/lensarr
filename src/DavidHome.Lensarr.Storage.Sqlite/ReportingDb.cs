using System.Text.Json;
using System.Diagnostics;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Core;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

internal static class ReportingDb
{
    // Large GROUP BY / materialized query intermediates may spill to temporary files.
    // Keep their page cache small instead of turning retained history into a process-wide memory cache.
    internal static Task ConfigureAsync(SqliteConnection connection, CancellationToken ct)
    {
        connection.CreateFunction<string, string, string>("cleanup_source_reference", AssetIdentity.SourceReference, isDeterministic: true);
        connection.CreateFunction<string?, string?>("reporting_email", PersonEmail.Normalize, isDeterministic: true);
        connection.CreateFunction<string?, string?>("reporting_username", PersonUsername.Normalize, isDeterministic: true);
        connection.CreateFunction<string?, string, bool>("reporting_placeholder_name", ImportedPerson.IsPlaceholderName, isDeterministic: true);
        connection.CreateFunction<string?, string?, bool>("reporting_username_match", PersonUsername.Matches, isDeterministic: true);
        return ExecuteAsync(connection, null, "PRAGMA temp_store=FILE; PRAGMA temp.cache_size=-2048;", ct);
    }

    internal static SqliteCommand Command(SqliteConnection connection, SqliteTransaction? transaction, string sql,
        params (string Name, object? Value)[] parameters)
    {
        if (Activity.Current?.Source == ReportingActivity.Source)
        {
            Activity.Current.AddEvent(new ActivityEvent("storage.sql.command"));
        }
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return command;
    }

    internal static async Task ExecuteAsync(SqliteConnection connection, SqliteTransaction? transaction, string sql,
        CancellationToken ct, params (string Name, object? Value)[] parameters)
    {
        await using var command = Command(connection, transaction, sql, parameters);
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    internal static async Task<T[]> ReadAsync<T>(SqliteConnection connection, SqliteTransaction? transaction, string sql,
        CancellationToken ct, params (string Name, object? Value)[] parameters)
    {
        await using var command = Command(connection, transaction, sql, parameters);
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var rows = new List<T>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            rows.Add(JsonSerializer.Deserialize<T>(reader.GetString(0), ModelJson.Options)!);
        }

        return [.. rows];
    }

    internal static async Task<string[]> KeysAsync(SqliteConnection connection, SqliteTransaction? transaction, string sql,
        CancellationToken ct, params (string Name, object? Value)[] parameters)
    {
        await using var command = Command(connection, transaction, sql, parameters);
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var rows = new List<string>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            rows.Add(reader.GetString(0));
        }

        return [.. rows];
    }

    internal static double Date(DateTimeOffset value) => value.ToUnixTimeMilliseconds() / 86400000.0 + 2440587.5;
    internal static DateTimeOffset? Date(object value) => value is DBNull ? null :
        DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round((Convert.ToDouble(value) - 2440587.5) * 86400000));
}
