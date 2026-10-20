using System.Text.Json;
using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Models;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace DavidHome.MediaLibrary.Reporting.Storage.Sqlite;

/// <summary>A parameterized SQLite document store with transactional, serialized writes.</summary>
public sealed class SqliteReportingStore : IReportingStore, IDisposable
{
    private readonly string _connectionString;
    private readonly SemaphoreSlim _writer = new(1, 1);

    /// <summary>Creates a SQLite store for the configured database path; directories are created if needed.</summary>
    /// <param name="path">The database location or provider-relative request route.</param>
    public SqliteReportingStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            DefaultTimeout = 30
        }.ToString();
    }

    /// <inheritdoc />
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        using var version = connection.CreateCommand();
        version.CommandText = "PRAGMA user_version";
        var schemaVersion = Convert.ToInt32(await version.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
        if (schemaVersion > 1)
        {
            throw new InvalidOperationException("This database belongs to a newer application version.");
        }
        using var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode=WAL;
            PRAGMA synchronous=FULL;
            CREATE TABLE IF NOT EXISTS documents (
                type TEXT NOT NULL,
                id TEXT NOT NULL,
                json TEXT NOT NULL CHECK(json_valid(json)),
                updated_at TEXT NOT NULL,
                PRIMARY KEY(type, id)
            );
            CREATE INDEX IF NOT EXISTS document_connection
                ON documents(type, json_extract(json, '$.connectionId'));
            CREATE INDEX IF NOT EXISTS document_sync_order
                ON documents(json_extract(json, '$.queuedAt') DESC, id DESC) WHERE type='SyncRun';
            PRAGMA user_version=1;
            """;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<T[]> ReadAllAsync<T>(CancellationToken cancellationToken = default) where T : Entity
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT json FROM documents WHERE type=$type ORDER BY id";
        command.Parameters.AddWithValue("$type", typeof(T).Name);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var result = new List<T>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(JsonSerializer.Deserialize<T>(reader.GetString(0), ModelJson.Options)!);
        }
        return result.ToArray();
    }

    /// <inheritdoc />
    public async Task<T?> ReadAsync<T>(string id, CancellationToken cancellationToken = default) where T : Entity
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        return await ReadDocumentAsync<T>(connection, null, id, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task WriteAsync<T>(T entity, CancellationToken cancellationToken = default) where T : Entity =>
        CommitAsync([ModelJson.Change(entity)], cancellationToken);

    /// <inheritdoc />
    public Task WriteManyAsync<T>(IEnumerable<T> entities, CancellationToken cancellationToken = default) where T : Entity =>
        CommitAsync(entities.Select(ModelJson.Change), cancellationToken);

    /// <inheritdoc />
    public Task DeleteAsync<T>(string id, CancellationToken cancellationToken = default) where T : Entity =>
        CommitAsync([new StoredChange(typeof(T).Name, id, null)], cancellationToken);

    /// <inheritdoc />
    public async Task CommitAsync(IEnumerable<StoredChange> changes, CancellationToken cancellationToken = default)
    {
        await _writer.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            using var transaction = connection.BeginTransaction();
            foreach (var change in changes)
            {
                await WriteDocumentAsync(connection, transaction, change, cancellationToken).ConfigureAwait(false);
            }
            transaction.Commit();
        }
        finally
        {
            _writer.Release();
        }
    }

    /// <inheritdoc />
    public async Task<T?> MutateAsync<T>(string id, Func<T?, T?> mutation, CancellationToken cancellationToken = default) where T : Entity
    {
        await _writer.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            using var transaction = connection.BeginTransaction();
            var existing = await ReadDocumentAsync<T>(connection, transaction, id, cancellationToken).ConfigureAwait(false);
            var updated = mutation(existing);
            if (updated is not null && updated.Id != id)
            {
                throw new InvalidOperationException("A document mutation cannot change its identity.");
            }
            await WriteDocumentAsync(connection, transaction,
                updated is null ? new(typeof(T).Name, id, null) : ModelJson.Change(updated), cancellationToken).ConfigureAwait(false);
            transaction.Commit();
            return updated;
        }
        finally
        {
            _writer.Release();
        }
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static async Task<T?> ReadDocumentAsync<T>(SqliteConnection connection, SqliteTransaction? transaction,
        string id, CancellationToken cancellationToken) where T : Entity
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT json FROM documents WHERE type=$type AND id=$id";
        command.Parameters.AddWithValue("$type", typeof(T).Name);
        command.Parameters.AddWithValue("$id", id);
        var json = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
        return json is null ? null : JsonSerializer.Deserialize<T>(json, ModelJson.Options);
    }

    private static async Task WriteDocumentAsync(SqliteConnection connection, SqliteTransaction transaction,
        StoredChange change, CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = change.Json is null
            ? "DELETE FROM documents WHERE type=$type AND id=$id"
            : "INSERT INTO documents(type,id,json,updated_at) VALUES($type,$id,$json,$at) " +
              "ON CONFLICT(type,id) DO UPDATE SET json=excluded.json,updated_at=excluded.updated_at";
        command.Parameters.AddWithValue("$type", change.Type);
        command.Parameters.AddWithValue("$id", change.Id);
        if (change.Json is not null)
        {
            command.Parameters.AddWithValue("$json", change.Json);
            command.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O"));
        }
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Releases resources owned by this application service.</summary>
    public void Dispose() => _writer.Dispose();
}
