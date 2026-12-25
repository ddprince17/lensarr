using System.Text.Json;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>Keyset document listings with allowlisted ordering, indexed dates and no exact count query.</summary>
/// <param name="path">The initialized application database path.</param>
public sealed class SqliteDocumentListing(string path) : IDocumentListing
{
    private readonly string databasePath = !string.IsNullOrWhiteSpace(path) ? path : throw new ArgumentException("Provide a database path.", nameof(path));
    private const string CleanupSource = """
        SELECT b.id,json_set(b.json,
            '$.status',CASE WHEN c.id IS NOT NULL AND json_extract(b.json,'$.status') NOT IN ('executing','completed') THEN 'cancelled' ELSE json_extract(b.json,'$.status') END,
            '$.cancellationRequestedAt',coalesce(json_extract(c.json,'$.requestedAt'),json_extract(b.json,'$.cancellationRequestedAt')),
            '$.cancelledBy',json_extract(c.json,'$.requestedBy'),
            '$.noticeAccepted',(SELECT count(*) FROM documents d WHERE d.type='ReportDelivery' AND json_extract(d.json,'$.batchId')=b.id AND json_extract(d.json,'$.batchRevision')=json_extract(b.json,'$.revision') AND json_extract(d.json,'$.status')='accepted'),
            '$.noticeExcluded',(SELECT count(*) FROM documents d WHERE d.type='ReportDelivery' AND json_extract(d.json,'$.batchId')=b.id AND json_extract(d.json,'$.batchRevision')=json_extract(b.json,'$.revision') AND json_extract(d.json,'$.status')='excluded'),
            '$.noticePending',(SELECT count(*) FROM documents d WHERE d.type='ReportDelivery' AND json_extract(d.json,'$.batchId')=b.id AND json_extract(d.json,'$.batchRevision')=json_extract(b.json,'$.revision') AND json_extract(d.json,'$.status') IN ('queued','sending')),
            '$.noticeFailed',(SELECT count(*) FROM documents d WHERE d.type='ReportDelivery' AND json_extract(d.json,'$.batchId')=b.id AND json_extract(d.json,'$.batchRevision')=json_extract(b.json,'$.revision') AND json_extract(d.json,'$.status')='failed'),
            '$.noticeUncertain',(SELECT count(*) FROM documents d WHERE d.type='ReportDelivery' AND json_extract(d.json,'$.batchId')=b.id AND json_extract(d.json,'$.batchRevision')=json_extract(b.json,'$.revision') AND json_extract(d.json,'$.status')='uncertain'),
            '$.readyEmailStatus',(SELECT json_extract(n.json,'$.status') FROM documents n WHERE n.type='CleanupReadyNotification' AND json_extract(n.json,'$.batchId')=b.id AND json_extract(n.json,'$.revision')=json_extract(b.json,'$.revision')),
            '$.readyEmailError',(SELECT json_extract(n.json,'$.error') FROM documents n WHERE n.type='CleanupReadyNotification' AND json_extract(n.json,'$.batchId')=b.id AND json_extract(n.json,'$.revision')=json_extract(b.json,'$.revision'))) AS json
        FROM documents b LEFT JOIN documents c ON c.type='CleanupCancellation' AND c.id=b.id AND json_extract(c.json,'$.revision')=json_extract(b.json,'$.revision')
        WHERE b.type='CleanupBatch'
        """;
    /// <inheritdoc />
    public async Task<CursorPage<T>> ReadAsync<T>(ListingRequest request, string? personId = null, CancellationToken cancellationToken = default) where T : Entity
    {
        using var activity = typeof(T) == typeof(CleanupPlanSummary) ? ReportingActivity.Source.StartActivity("cleanup.plan-summaries") : null;
        var type = typeof(T) == typeof(CleanupPlanSummary) ? typeof(CleanupBatch) : typeof(T);
        var (field, descending) = type.Name switch
        {
            nameof(AuditEntry) => ("at", true),
            nameof(CleanupBatch) or nameof(KeepRequest) or nameof(ReportDelivery) => ("createdAt", true),
            nameof(Protection) => ("name", false),
            _ => throw new ArgumentException("This document type is not an exposed listing.")
        };
        var searchFields = type.Name switch
        {
            nameof(AuditEntry) => new[] { "actor", "action", "detail" },
            nameof(CleanupBatch) => ["name", "createdBy", "status"],
            nameof(KeepRequest) => ["reason", "status"],
            nameof(ReportDelivery) => ["recipient", "status"],
            nameof(Protection) => ["name", "createdBy", "prompt"],
            _ => ["username", "role"]
        };
        var searchable = string.Join("||' '||", searchFields.Select(name => $"coalesce(json_extract(json,'$.{name}'),'')"));
        var expression = descending ? $"julianday(json_extract(json,'$.{field}'))" : $"upper(json_extract(json,'$.{field}'))";
        var cursor = new ListingCursor(request, type.Name + ":" + personId, [new(expression, descending), new("id")]);
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databasePath, Mode = SqliteOpenMode.ReadOnly }.ToString());
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await ReportingDb.ConfigureAsync(connection, cancellationToken).ConfigureAwait(false);
        await using var command = ReportingDb.Command(connection, null, "");
        var json = type == typeof(ReportDelivery) ? "json_remove(json,'$.html','$.subject')" : "json";
        if (typeof(T) == typeof(CleanupPlanSummary))
        {
            json = """
                json_set(json_remove(json,'$.targets'),'$.targets',json('[]'),
                  '$.targetCount',json_array_length(json,'$.targets'),
                  '$.singleTargetTitle',CASE WHEN json_array_length(json,'$.targets')=1 THEN json_extract(json,'$.targets[0].title') END,
                  '$.singleTargetIssue',CASE WHEN json_array_length(json,'$.targets')=1 AND json_extract(json,'$.status')='completed'
                    AND json_extract(json,'$.targets[0].status') IN ('skipped','failed','uncertain') THEN json_extract(json,'$.targets[0].result') END,
                  '$.totalEstimatedBytes',coalesce((SELECT sum(json_extract(t.value,'$.estimatedBytes')) FROM json_each(listed.json,'$.targets') t),0),
                  '$.hasAttemptedActions',json(CASE WHEN EXISTS(SELECT 1 FROM json_each(listed.json,'$.targets') t,json_each(t.value,'$.actions') a WHERE json_extract(a.value,'$.attemptedAt') IS NOT NULL) THEN 'true' ELSE 'false' END),
                  '$.hasUncertainTargets',json(CASE WHEN EXISTS(SELECT 1 FROM json_each(listed.json,'$.targets') t WHERE json_extract(t.value,'$.status')='uncertain') THEN 'true' ELSE 'false' END),
                  '$.hasFailedTargets',json(CASE WHEN EXISTS(SELECT 1 FROM json_each(listed.json,'$.targets') t WHERE json_extract(t.value,'$.status')='failed') THEN 'true' ELSE 'false' END),
                  '$.deletedTargetCount',(SELECT count(*) FROM json_each(listed.json,'$.targets') t WHERE json_extract(t.value,'$.status')='deleted' OR coalesce(json_array_length(t.value,'$.deletedSourceItemIds'),0)>0 OR EXISTS(SELECT 1 FROM json_each(t.value,'$.actions') a WHERE json_extract(a.value,'$.kind')='delete' AND json_extract(a.value,'$.status')='succeeded')),
                  '$.changedTargetCount',(SELECT count(*) FROM json_each(listed.json,'$.targets') t WHERE json_extract(t.value,'$.status')='deleted' OR coalesce(json_array_length(t.value,'$.deletedSourceItemIds'),0)>0 OR EXISTS(SELECT 1 FROM json_each(t.value,'$.actions') a WHERE json_extract(a.value,'$.status')='succeeded')),
                  '$.completedTargetCount',(SELECT count(*) FROM json_each(listed.json,'$.targets') t WHERE json_extract(t.value,'$.status')='deleted'),
                  '$.skippedTargetCount',(SELECT count(*) FROM json_each(listed.json,'$.targets') t WHERE json_extract(t.value,'$.status')='skipped'),
                  '$.failedTargetCount',(SELECT count(*) FROM json_each(listed.json,'$.targets') t WHERE json_extract(t.value,'$.status')='failed'),
                  '$.uncertainTargetCount',(SELECT count(*) FROM json_each(listed.json,'$.targets') t WHERE json_extract(t.value,'$.status')='uncertain' OR EXISTS(SELECT 1 FROM json_each(t.value,'$.actions') a WHERE json_extract(a.value,'$.status')='uncertain') OR (json_extract(t.value,'$.attemptedAt') IS NOT NULL AND coalesce(json_array_length(t.value,'$.actions'),0)=0 AND json_extract(t.value,'$.status')<>'deleted')),
                  '$.monitoringSucceededCount',(SELECT count(*) FROM json_each(listed.json,'$.targets') t,json_each(t.value,'$.actions') a WHERE json_extract(a.value,'$.kind')='unmonitor' AND json_extract(a.value,'$.status')='succeeded'),
                  '$.recordsVersion',(SELECT updated_at FROM documents d WHERE d.type='CleanupBatch' AND d.id=listed.id))
                """;
        }
        var source = type == typeof(CleanupBatch) ? CleanupSource : $"SELECT id,json FROM documents WHERE type='{type.Name}'";
        var status = request.Activity switch
        {
            "active" when type == typeof(CleanupBatch) => "json_extract(json,'$.status') NOT IN ('cancelled','completed')",
            "history" when type == typeof(CleanupBatch) => "json_extract(json,'$.status') IN ('cancelled','completed')",
            "issues" when type == typeof(CleanupBatch) => "json_extract(json,'$.status') IN ('cancelled','completed') AND EXISTS(SELECT 1 FROM json_each(listed.json,'$.targets') t WHERE json_extract(t.value,'$.status')='uncertain')",
            "published" when type == typeof(CleanupBatch) => "json_extract(json,'$.status') IN ('notices','waiting','ready')",
            _ => "($status IS NULL OR json_extract(json,'$.status')=$status)"
        };
        command.CommandText = $"""
            SELECT {json} AS document,{cursor.Columns} FROM ({source}) listed WHERE {cursor.Predicate(command)}
            {(personId is null ? "" : "AND json_extract(json,'$.personId')=$person")}
            AND {status}
            AND ($search='' OR instr(upper({searchable}),$search)>0)
            ORDER BY {cursor.OrderBy} LIMIT $limit
            """;
        cursor.AddPeriod(command, request);
        command.Parameters.AddWithValue("$type", type.Name);
        command.Parameters.AddWithValue("$person", (object?)personId ?? DBNull.Value);
        command.Parameters.AddWithValue("$status", request.Activity == "all" ? DBNull.Value : request.Activity);
        command.Parameters.AddWithValue("$search", request.Search?.Trim().ToUpperInvariant() ?? "");
        return await SqliteReportingQueries.PageAsync(command, request, cursor,
            reader => JsonSerializer.Deserialize<T>((string)reader["document"], ModelJson.Options)!, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<CursorPage<CleanupTarget>> CleanupTargetsAsync(string batchId, int revision, string? version, ListingRequest request, CancellationToken cancellationToken = default)
    {
        using var activity = ReportingActivity.Source.StartActivity("cleanup.plan-targets");
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databasePath, Mode = SqliteOpenMode.ReadOnly }.ToString());
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        connection.CreateFunction<string, string>("cleanup_plan_upper", static value => value.ToUpperInvariant(), isDeterministic: true);
        await using var transaction = connection.BeginTransaction(deferred: true);
        await using var header = ReportingDb.Command(connection, transaction,
            "SELECT json_extract(json,'$.revision'),updated_at FROM documents WHERE type='CleanupBatch' AND id=$id", ("$id", batchId));
        string currentVersion;
        await using (var reader = await header.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                throw new ReportingException("Plan not found.", 404);
            }
            currentVersion = reader.GetString(1);
            if (reader.GetInt32(0) != revision || version is not null && version != currentVersion)
            {
                throw new ReportingException("The plan records changed. Refresh the plan before continuing.", 409);
            }
        }
        var cursor = new ListingCursor(request, "cleanup-targets:" + batchId + ":" + revision + ":" + currentVersion, [new("position")]);
        await using var command = ReportingDb.Command(connection, transaction, "");
        command.CommandText = """
            WITH frozen AS (SELECT CAST(t.key AS INTEGER) position,t.value json FROM documents b,json_each(b.json,'$.targets') t
              WHERE b.type='CleanupBatch' AND b.id=$id AND json_extract(b.json,'$.revision')=$revision)
            SELECT json AS document,
            """ + cursor.Columns + " FROM frozen WHERE " + cursor.Predicate(command) + """
             AND ($search='' OR instr(cleanup_plan_upper(coalesce(json_extract(json,'$.title'),'')||' '||coalesce(json_extract(json,'$.itemKey'),'')),$search)>0)
            """ + " ORDER BY " + cursor.OrderBy + " LIMIT $limit";
        command.Parameters.AddWithValue("$id", batchId);
        command.Parameters.AddWithValue("$revision", revision);
        command.Parameters.AddWithValue("$search", request.Search?.Trim().ToUpperInvariant() ?? "");
        cursor.AddPeriod(command, request);
        return await SqliteReportingQueries.PageAsync(command, request, cursor,
            reader => JsonSerializer.Deserialize<CleanupTarget>((string)reader["document"], ModelJson.Options)!, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<CleanupPlanCounts> CleanupCountsAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databasePath, Mode = SqliteOpenMode.ReadOnly }.ToString());
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = ReportingDb.Command(connection, null, $"""
            SELECT coalesce(sum(json_extract(json,'$.status') NOT IN ('cancelled','completed')),0),
                coalesce(sum(json_extract(json,'$.status') IN ('cancelled','completed')),0),
                coalesce(sum(json_extract(json,'$.status')='ready'),0),
                coalesce(sum(json_extract(json,'$.status')='cancelled'),0),
                coalesce(sum(json_extract(json,'$.status')='completed'),0),
                coalesce(sum(json_extract(json,'$.status') IN ('cancelled','completed') AND EXISTS(SELECT 1 FROM json_each(listed.json,'$.targets') t WHERE json_extract(t.value,'$.status')='uncertain')),0),
                (SELECT count(*) FROM documents k WHERE k.type='KeepRequest' AND json_extract(k.json,'$.status')='pending')
            FROM ({CleanupSource}) listed
            """);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        return new(reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(3), reader.GetInt32(4), reader.GetInt32(5), reader.GetInt32(6));
    }
}
