using System.Text.Json;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>Short indexed ownership checks and SQLite-writer-serialized draft claims.</summary>
/// <param name="path">The application-owned SQLite database.</param>
public sealed class SqliteCleanupPlanOwnership(string path) : ICleanupPlanOwnership
{
    internal const string ConflictsSql = """
        WITH selected AS MATERIALIZED(SELECT value FROM json_each($scopes)), matches AS (
          SELECT json_extract(s.value,'$.item') item,o.batch,o.name
          FROM selected s JOIN cleanup_plan_scopes o
            ON o.root IN (SELECT value FROM json_each(s.value,'$.roots'))
          WHERE json_extract(s.value,'$.season') IS NULL OR o.season IS NULL
            OR o.season=json_extract(s.value,'$.season') AND
              (json_extract(s.value,'$.episode') IS NULL OR o.episode IS NULL OR o.episode=json_extract(s.value,'$.episode'))
          UNION
          SELECT json_extract(s.value,'$.item'),r.batch,o.name FROM selected s,json_each(s.value,'$.resources') resource
          JOIN cleanup_plan_resources r ON r.kind=json_extract(resource.value,'$.kind') AND r.key=json_extract(resource.value,'$.key')
          JOIN cleanup_plan_scopes o ON o.batch=r.batch AND o.item=r.item
        ), counts AS(SELECT item,min(batch) batch,count(DISTINCT batch) count FROM matches WHERE $exclude IS NULL OR batch<>$exclude GROUP BY item)
        SELECT c.item,c.batch,min(m.name),c.count FROM counts c JOIN matches m ON m.item=c.item AND m.batch=c.batch
        GROUP BY c.item,c.batch,c.count ORDER BY c.item
        """;

    /// <inheritdoc />
    public async Task<CleanupPlanConflict[]> CheckAsync(CatalogTitle[] scopes, CancellationToken ct, string? excludeBatchId = null)
    {
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        return await CheckAsync(connection, transaction, scopes, ct, excludeBatchId).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task CreateAsync(CleanupBatch batch, CatalogTitle[] scopes, string actor, CancellationToken ct)
    {
        if (batch.Status != BatchStatus.Draft || scopes.Length is < 1 or > 200 || batch.Targets.Count != scopes.Length ||
            scopes.Any(scope => !batch.Targets.Any(target => target.ItemKey == scope.Key && target.Fingerprint == scope.Fingerprint)))
        {
            throw new ReportingException("The proposed selection changed. Refresh the preview before creating a draft.", 409);
        }
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        var conflicts = await CheckAsync(connection, transaction, scopes, ct).ConfigureAwait(false);
        if (conflicts.Length > 0)
        {
            throw new ReportingException(conflicts.Any(conflict => !conflict.IndexReady)
                ? "Existing plan ownership is still being indexed. Refresh before creating a draft."
                : "Some selected scopes already belong to an active plan. Review the owning plans before creating a draft.", 409)
            { CleanupPlans = conflicts };
        }
        var audit = new AuditEntry { At = batch.CreatedAt, Actor = actor, Action = "batch.created", Detail = batch.Id };
        var changes = new ReportingChanges();
        foreach (var change in new[] { ModelJson.Change(batch), ModelJson.Change(audit) })
        {
            changes.Add(change, null);
            await SqliteReportingStore.WriteDocumentAsync(connection, transaction, change, ct, insertOnly: true).ConfigureAwait(false);
        }
        await new ReportingProjection(connection, transaction).ApplyAsync(changes, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        transaction.Commit();
    }

    /// <inheritdoc />
    public async Task<CursorPage<CleanupPlanOwner>> OwnersAsync(string itemKey, ListingRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(itemKey) || itemKey.Length > 300)
        {
            throw new ReportingException("Choose one exact catalog scope.");
        }
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        await using var ready = ReportingDb.Command(connection, transaction, "SELECT ready FROM cleanup_plan_index WHERE id=1 AND version=1");
        if (Convert.ToInt32(await ready.ExecuteScalarAsync(ct).ConfigureAwait(false) ?? 0) != 1)
        {
            throw new ReportingException("Existing plan ownership is still being indexed.", 409);
        }
        var revision = await ReportingTvCatalog.RevisionAsync(connection, transaction, ct).ConfigureAwait(false);
        var cursor = ReportingTvCursor.Create(request, "cleanup-owners:" + itemKey, [new("batch")], revision);
        await using var command = ReportingDb.Command(connection, transaction, "", ("$keys", JsonSerializer.Serialize(new[] { itemKey })));
        command.CommandText = ReportingCleanupOwnership.Matches + """
            , owners AS(SELECT m.batch,min(m.name) name,max(o.revision) revision FROM matches m
              JOIN cleanup_plan_scopes o ON o.batch=m.batch GROUP BY m.batch)
            SELECT batch,name,revision FROM owners WHERE
            """ + " " + cursor.Predicate(command) + " ORDER BY batch LIMIT $limit";
        command.Parameters.AddWithValue("$limit", request.PageSize + 1);
        var rows = new List<CleanupPlanOwner>();
        string? next = null;
        var more = false;
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            if (rows.Count == request.PageSize)
            {
                more = true;
                break;
            }
            rows.Add(new(reader.GetString(0), reader.GetString(1), reader.GetInt32(2)));
            next = cursor.Encode([reader.GetString(0)]);
        }
        return new([.. rows], more, more ? ReportingTvCursor.Encode(next, revision) : null, request.PageSize);
    }

    /// <inheritdoc />
    public async Task<bool> CatchUpAsync(int limit, CancellationToken ct)
    {
        if (limit is < 1 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(limit));
        }
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        await using var metadata = ReportingDb.Command(connection, transaction, "SELECT after_id,high_id,ready FROM cleanup_plan_index WHERE id=1");
        string after;
        string high;
        await using (var reader = await metadata.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                throw new ReportingException("Ownership index preparation metadata is unavailable.", 409);
            }
            if (reader.GetBoolean(2))
            {
                return true;
            }
            after = reader.GetString(0);
            high = reader.GetString(1);
        }
        var ids = await ReportingDb.KeysAsync(connection, transaction, """
            SELECT id FROM documents WHERE type='CleanupBatch' AND id>$after AND id<=$high ORDER BY id LIMIT $limit
            """, ct, ("$after", after), ("$high", high), ("$limit", limit)).ConfigureAwait(false);
        foreach (var id in ids)
        {
            await ReportingDb.ExecuteAsync(connection, transaction, CleanupOwnershipSchema.Refresh("$id"), ct, ("$id", id)).ConfigureAwait(false);
        }
        var ready = ids.Length < limit;
        await ReportingDb.ExecuteAsync(connection, transaction,
            "UPDATE cleanup_plan_index SET after_id=$after,ready=$ready WHERE id=1", ct,
            ("$after", ids.LastOrDefault() ?? after), ("$ready", ready ? 1 : 0)).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        transaction.Commit();
        return ready;
    }

    internal static async Task<CleanupPlanConflict[]> CheckAsync(SqliteConnection connection, SqliteTransaction transaction, CatalogTitle[] scopes, CancellationToken ct, string? excludeBatchId = null)
    {
        if (scopes.Length is < 1 or > 200)
        {
            throw new ReportingException("Select between one and two hundred explicit scopes.");
        }
        await using var readiness = ReportingDb.Command(connection, transaction, "SELECT ready FROM cleanup_plan_index WHERE id=1 AND version=1");
        if (Convert.ToInt32(await readiness.ExecuteScalarAsync(ct).ConfigureAwait(false) ?? 0) != 1)
        {
            return scopes.Select(scope => new CleanupPlanConflict(scope.Key, null, null, 0, false)).ToArray();
        }
        var rows = scopes.Select(scope => new
        {
            item = scope.Key, roots = scope.Aliases.Select(CleanupScopes.ParentKey).Append(CleanupScopes.ParentKey(scope.Key)).Distinct(),
            season = scope.SeasonNumber, episode = scope.EpisodeNumber,
            resources = scope.Sources.Concat(scope.Leaves).Select(source => new { kind = "source", key = source.Id })
                .Concat(scope.AssetKeys.Concat(scope.FileReferenceKeys).Select(key => new { kind = "file", key })).Distinct()
        });
        await using var command = ReportingDb.Command(connection, transaction, ConflictsSql, ("$scopes", JsonSerializer.Serialize(rows)), ("$exclude", excludeBatchId));
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var conflicts = new List<CleanupPlanConflict>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            conflicts.Add(new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(3), true));
        }
        return [.. conflicts];
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWrite, DefaultTimeout = 1 }.ToString());
        try
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
            await ReportingDb.ConfigureAsync(connection, ct).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
