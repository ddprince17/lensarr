using System.Diagnostics;
using System.Text.Json;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>A parameterized SQLite document store with transactional, serialized writes.</summary>
public sealed class SqliteReportingStore : IReportingStore, IDisposable
{
    private readonly ILogger<SqliteReportingStore>? _logger;
    private readonly IReportingInitializationProgress? _progress;
    private readonly DavidHome.Lensarr.Core.NoticeChangeSignal? _noticeChanges;
    private readonly string _connectionString;
    private readonly int _cleanupReviewLeadHours;
    private readonly SemaphoreSlim _writer = new(1, 1);

    /// <summary>Creates a SQLite store for the configured database path; directories are created if needed.</summary>
    /// <param name="path">The database location or provider-relative request route.</param>
    /// <param name="logger">Optional application logging for reporting preparation.</param>
    /// <param name="progress">Optional database-free startup progress.</param>
    /// <param name="noticeChanges">Optional committed-state notifications for public notice views.</param>
    /// <param name="cleanupReviewLeadHours">Validated host-managed provisional preparation lead time.</param>
    public SqliteReportingStore(string path, ILogger<SqliteReportingStore>? logger = null, IReportingInitializationProgress? progress = null, DavidHome.Lensarr.Core.NoticeChangeSignal? noticeChanges = null, int cleanupReviewLeadHours = 4)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (cleanupReviewLeadHours is < 1 or > 168)
        {
            throw new ArgumentOutOfRangeException(nameof(cleanupReviewLeadHours));
        }
        _cleanupReviewLeadHours = cleanupReviewLeadHours;
        _logger = logger;
        _progress = progress;
        _noticeChanges = noticeChanges;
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
        using var cancellation = new ReportingInitializationCancellation(connection, cancellationToken);
        try
        {
            await PrepareAsync(connection, cancellationToken).ConfigureAwait(false);
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode == 9 && cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException("Reporting preparation was cancelled.", exception, cancellationToken);
        }
    }

    private async Task PrepareAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        var schemaTimer = BeginPreparation("database-schema");
        await using var version = connection.CreateCommand();
        version.CommandText = "PRAGMA user_version";
        var schemaVersion = Convert.ToInt32(await version.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
        if (schemaVersion > 2)
        {
            throw new InvalidOperationException("This database belongs to a newer application version.");
        }

        await using var command = connection.CreateCommand();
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
            CREATE INDEX IF NOT EXISTS document_notice_due
                ON documents(coalesce(julianday(json_extract(json,'$.nextAttemptAt')),0),id)
                WHERE type='ReportDelivery' AND json_extract(json,'$.status') IN ('queued','deferred','paused');
            CREATE INDEX IF NOT EXISTS document_notice_sending
                ON documents(id) WHERE type='ReportDelivery' AND json_extract(json,'$.status')='sending';
            CREATE INDEX IF NOT EXISTS document_notice_progress
                ON documents(json_extract(json,'$.batchId'),json_extract(json,'$.batchRevision'),julianday(json_extract(json,'$.createdAt')) DESC,id)
                WHERE type='ReportDelivery';
            CREATE INDEX IF NOT EXISTS document_notice_failed
                ON documents(json_extract(json,'$.batchId'),json_extract(json,'$.batchRevision'),id)
                WHERE type='ReportDelivery' AND json_extract(json,'$.status')='failed';
            CREATE INDEX IF NOT EXISTS document_notice_created
                ON documents(julianday(json_extract(json,'$.createdAt')) DESC,id) WHERE type='ReportDelivery';
            CREATE INDEX IF NOT EXISTS document_readiness_queue
                ON documents(json_extract(json,'$.status'),id) WHERE type='CleanupReadyNotification';
            CREATE INDEX IF NOT EXISTS document_person_merge
                ON documents(json_extract(json,'$.mergedIntoId'),id) WHERE type='Person';
            CREATE INDEX IF NOT EXISTS document_account_person
                ON documents(json_extract(json,'$.personId'),id) WHERE type='ExternalUser';
            CREATE INDEX IF NOT EXISTS document_account_system_profile
                ON documents(json_extract(json,'$.systemProfileId'),id) WHERE type='ExternalUser';
            CREATE INDEX IF NOT EXISTS document_account_external
                ON documents(json_extract(json,'$.externalId'),id) WHERE type='ExternalUser';

            """;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        await ReportingDb.ExecuteAsync(connection, transaction, ReportingSchema.Sql, cancellationToken).ConfigureAwait(false);
        await ReportingDb.ExecuteAsync(connection, transaction, PublicNoticeStorage.Schema, cancellationToken).ConfigureAwait(false);
        await ReportingDb.ExecuteAsync(connection, transaction, CleanupOwnershipSchema.Sql, cancellationToken).ConfigureAwait(false);
        await ReportingDb.ExecuteAsync(connection, transaction, CleanupReviewSchema.Sql, cancellationToken).ConfigureAwait(false);
        await ReportingDb.ExecuteAsync(connection, transaction,
            "UPDATE cleanup_review_config SET lead_hours=$hours WHERE id=1", cancellationToken,
            ("$hours", _cleanupReviewLeadHours)).ConfigureAwait(false);
        EndPreparation("database-schema", schemaTimer);
        var reportingTimer = BeginPreparation("reporting-indexes");
        await using var indexed = ReportingDb.Command(connection, transaction, "SELECT version FROM reporting_state WHERE id=1");
        if (await indexed.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is null)
        {
            _logger?.LogInformation("Preparing reporting indexes. Existing playback history is processed in partitions before library operations are enabled.");
            await new ReportingProjection(connection, transaction).RebuildAsync(cancellationToken).ConfigureAwait(false);
            _logger?.LogInformation("Reporting indexes are ready.");
        }
        await ReportingDb.ExecuteAsync(connection, transaction, "PRAGMA user_version=2", cancellationToken).ConfigureAwait(false);
        EndPreparation("reporting-indexes", reportingTimer);
        var peopleTimer = BeginPreparation("person-lookups");
        await new ReportingProjection(connection, transaction).RebuildPersonMatchesAsync(cancellationToken).ConfigureAwait(false);
        EndPreparation("person-lookups", peopleTimer);
        var tvTimer = BeginPreparation("tv-index");
        await ReportingTvCatalog.EnsureAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        transaction.Commit();
        EndPreparation("tv-index", tvTimer);
    }

    private Stopwatch BeginPreparation(string stage)
    {
        _progress?.Report(stage);
        _logger?.LogInformation("Reporting preparation {Stage} started.", stage);
        return Stopwatch.StartNew();
    }

    private void EndPreparation(string stage, Stopwatch elapsed)
    {
        _logger?.LogInformation("Reporting preparation {Stage} completed in {ElapsedMilliseconds} ms.", stage, elapsed.ElapsedMilliseconds);
    }

    /// <inheritdoc />
    public async Task<T[]> ReadManyAsync<T>(string[] ids, CancellationToken cancellationToken = default) where T : Entity
    {
        if (ids.Length > 4000 || ids.Any(id => string.IsNullOrWhiteSpace(id) || id.Length > 500))
        {
            throw new ArgumentException("Read a bounded set of exact document IDs.", nameof(ids));
        }
        if (ids.Length == 0)
        {
            return [];
        }
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        return await ReportingDb.ReadAsync<T>(connection, null,
            "SELECT json FROM documents WHERE type=$type AND id IN (SELECT value FROM json_each($ids)) ORDER BY id",
            cancellationToken, ("$type", typeof(T).Name), ("$ids", JsonSerializer.Serialize(ids.Distinct(StringComparer.Ordinal)))).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<T[]> ReadAllAsync<T>(CancellationToken cancellationToken = default) where T : Entity
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT json FROM documents WHERE type=$type ORDER BY id";
        command.Parameters.AddWithValue("$type", typeof(T).Name);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var result = new List<T>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(JsonSerializer.Deserialize<T>(reader.GetString(0), ModelJson.Options)!);
        }
        return [.. result];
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
    public Task CommitAsync(IEnumerable<StoredChange> changes, CancellationToken cancellationToken = default) =>
        CommitCoreAsync(changes, null, cancellationToken);

    /// <inheritdoc />
    public Task CommitWithProgressAsync(IEnumerable<StoredChange> changes, IProgress<StorageWriteProgress> progress, CancellationToken cancellationToken = default) =>
        CommitCoreAsync(changes, progress, cancellationToken);

    private async Task CommitCoreAsync(IEnumerable<StoredChange> changes, IProgress<StorageWriteProgress>? progress, CancellationToken cancellationToken)
    {
        int? total = changes.TryGetNonEnumeratedCount(out var count) ? count : null;
        progress?.Report(new StorageWriteProgress(StorageWriteStage.Waiting, 0, total));
        var elapsed = Stopwatch.StartNew();
        using var wait = ReportingActivity.Source.StartActivity("storage.write.wait");
        await _writer.WaitAsync(cancellationToken).ConfigureAwait(false);
        var waitMilliseconds = elapsed.Elapsed.TotalMilliseconds;
        wait?.Stop();
        try
        {
            await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = connection.BeginTransaction();
            var beginMilliseconds = elapsed.Elapsed.TotalMilliseconds - waitMilliseconds;
            using var write = ReportingActivity.Source.StartActivity("storage.write.transaction");
            var projection = new ReportingChanges();
            var canonicalStart = elapsed.Elapsed.TotalMilliseconds;
            var changedDocuments = 0;
            var changedTypes = new HashSet<string>();
            var processed = 0;
            progress?.Report(new StorageWriteProgress(StorageWriteStage.Canonical, processed, total));
            foreach (var change in changes)
            {
                await using var prior = ReportingDb.Command(connection, transaction, "SELECT json FROM documents WHERE type=$type AND id=$id",
                    ("$type", change.Type), ("$id", change.Id));
                var before = await prior.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
                if (before != change.Json)
                {
                    projection.Add(change, before);
                    await WriteDocumentAsync(connection, transaction, change, cancellationToken).ConfigureAwait(false);
                    changedDocuments++;
                    changedTypes.Add(change.Type);
                }
                processed++;
                if (processed % 256 == 0 || processed == total)
                {
                    progress?.Report(new StorageWriteProgress(StorageWriteStage.Canonical, processed, total));
                }
            }
            var canonicalMilliseconds = elapsed.Elapsed.TotalMilliseconds - canonicalStart;
            progress?.Report(new StorageWriteProgress(StorageWriteStage.Projection, processed, total));
            var projectionStart = elapsed.Elapsed.TotalMilliseconds;
            var reporting = new ReportingProjection(connection, transaction);
            using (ReportingActivity.Source.StartActivity("storage.write.projection"))
            {
                await reporting.ApplyAsync(projection, cancellationToken).ConfigureAwait(false);
            }
            var projectionMilliseconds = elapsed.Elapsed.TotalMilliseconds - projectionStart;
            var commitStart = elapsed.Elapsed.TotalMilliseconds;
            progress?.Report(new StorageWriteProgress(StorageWriteStage.Commit, processed, total));
            cancellationToken.ThrowIfCancellationRequested();
            transaction.Commit();
            _noticeChanges?.Committed(changedTypes);
            var metrics = reporting.Metrics;
            _logger?.LogInformation("Storage commit completed: total {TotalMilliseconds} ms, wait {WriterWaitMilliseconds} ms, begin {BeginMilliseconds} ms, canonical {CanonicalMilliseconds} ms, projection {ProjectionMilliseconds} ms, commit {CommitMilliseconds} ms; documents {ChangedDocuments}, partitions {Partitions}, full event rewrites {RewrittenEvents}, titles {Titles}, global event refreshes {GlobalEventRefreshes}, global usage refreshes {GlobalUsageRefreshes}.",
                elapsed.Elapsed.TotalMilliseconds, waitMilliseconds, beginMilliseconds, canonicalMilliseconds, projectionMilliseconds, elapsed.Elapsed.TotalMilliseconds - commitStart,
                changedDocuments, metrics.Partitions, metrics.RewrittenEvents, metrics.Titles, metrics.GlobalEventRefreshes, metrics.GlobalUsageRefreshes);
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
            await using var transaction = connection.BeginTransaction();
            var existing = await ReadDocumentAsync<T>(connection, transaction, id, cancellationToken).ConfigureAwait(false);
            var updated = mutation(existing);
            if (updated is not null && updated.Id != id)
            {
                throw new InvalidOperationException("A document mutation cannot change its identity.");
            }
            var change = updated is null ? new(typeof(T).Name, id, null) : ModelJson.Change(updated);
            var projection = new ReportingChanges();
            projection.Add(change, existing is null ? null : ModelJson.Change(existing).Json);
            await WriteDocumentAsync(connection, transaction, change, cancellationToken).ConfigureAwait(false);
            await new ReportingProjection(connection, transaction).ApplyAsync(projection, cancellationToken).ConfigureAwait(false);
            transaction.Commit();
            _noticeChanges?.Committed([change.Type]);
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
        connection.CreateFunction<string, string, string>("reporting_key", (first, second) => Core.Identity.For(first, second), isDeterministic: true);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await ReportingDb.ConfigureAsync(connection, cancellationToken).ConfigureAwait(false);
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
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT json FROM documents WHERE type=$type AND id=$id";
        command.Parameters.AddWithValue("$type", typeof(T).Name);
        command.Parameters.AddWithValue("$id", id);
        var json = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
        return json is null ? null : JsonSerializer.Deserialize<T>(json, ModelJson.Options);
    }

    internal static async Task WriteDocumentAsync(SqliteConnection connection, SqliteTransaction transaction,
        StoredChange change, CancellationToken cancellationToken, bool insertOnly = false)
    {
        if (change.Type is nameof(NoticeRecipientAcknowledgement) or nameof(NoticeRecipientAcknowledgementRevocation))
        {
            if (change.Json is null)
            {
                throw new ReportingException("Explicit notice approvals and their revocations are immutable. Review the plan instead of deleting their history.", 409);
            }
            insertOnly = true;
        }
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = change.Json is null
            ? "DELETE FROM documents WHERE type=$type AND id=$id"
            : "INSERT INTO documents(type,id,json,updated_at) VALUES($type,$id,$json,$at) " +
              (insertOnly ? "" : "ON CONFLICT(type,id) DO UPDATE SET json=excluded.json,updated_at=excluded.updated_at");
        command.Parameters.AddWithValue("$type", change.Type);
        command.Parameters.AddWithValue("$id", change.Id);
        if (change.Json is not null)
        {
            command.Parameters.AddWithValue("$json", change.Json);
            command.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O"));
        }
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await PublicNoticeStorage.ApplyAsync(connection, transaction, change, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Releases resources owned by this application service.</summary>
    public void Dispose() => _writer.Dispose();
}
