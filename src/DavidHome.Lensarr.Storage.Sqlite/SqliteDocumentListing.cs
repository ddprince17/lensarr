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
        var (field, descending) = typeof(T).Name switch
        {
            nameof(AuditEntry) => ("at", true),
            nameof(CleanupBatch) or nameof(KeepRequest) or nameof(ReportDelivery) => ("createdAt", true),
            nameof(Protection) => ("name", false),
            _ => throw new ArgumentException("This document type is not an exposed listing.")
        };
        var searchFields = typeof(T).Name switch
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
        var cursor = new ListingCursor(request, typeof(T).Name + ":" + personId, [new(expression, descending), new("id")]);
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databasePath, Mode = SqliteOpenMode.ReadOnly }.ToString());
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await ReportingDb.ConfigureAsync(connection, cancellationToken).ConfigureAwait(false);
        await using var command = ReportingDb.Command(connection, null, "");
        var json = typeof(T) == typeof(ReportDelivery) ? "json_remove(json,'$.html','$.subject')" : "json";
        var source = typeof(T) == typeof(CleanupBatch) ? CleanupSource : $"SELECT id,json FROM documents WHERE type='{typeof(T).Name}'";
        var status = request.Activity switch
        {
            "active" when typeof(T) == typeof(CleanupBatch) => "json_extract(json,'$.status') NOT IN ('cancelled','completed')",
            "history" when typeof(T) == typeof(CleanupBatch) => "json_extract(json,'$.status') IN ('cancelled','completed')",
            "issues" when typeof(T) == typeof(CleanupBatch) => "json_extract(json,'$.status') IN ('cancelled','completed') AND EXISTS(SELECT 1 FROM json_each(listed.json,'$.targets') t WHERE json_extract(t.value,'$.status')='uncertain')",
            "published" when typeof(T) == typeof(CleanupBatch) => "json_extract(json,'$.status') IN ('notices','waiting','ready')",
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
        command.Parameters.AddWithValue("$type", typeof(T).Name);
        command.Parameters.AddWithValue("$person", (object?)personId ?? DBNull.Value);
        command.Parameters.AddWithValue("$status", request.Activity == "all" ? DBNull.Value : request.Activity);
        command.Parameters.AddWithValue("$search", request.Search?.Trim().ToUpperInvariant() ?? "");
        return await SqliteReportingQueries.PageAsync(command, request, cursor,
            reader => JsonSerializer.Deserialize<T>((string)reader["document"], ModelJson.Options)!, cancellationToken).ConfigureAwait(false);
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
