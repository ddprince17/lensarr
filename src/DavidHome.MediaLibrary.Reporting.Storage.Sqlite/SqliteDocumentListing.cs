using System.Text.Json;
using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.MediaLibrary.Reporting.Storage.Sqlite;

/// <summary>Keyset document listings with allowlisted ordering, indexed dates and no exact count query.</summary>
/// <param name="path">The initialized application database path.</param>
public sealed class SqliteDocumentListing(string path) : IDocumentListing
{
    private readonly string databasePath = !string.IsNullOrWhiteSpace(path) ? path : throw new ArgumentException("Provide a database path.", nameof(path));
    /// <inheritdoc />
    public async Task<CursorPage<T>> ReadAsync<T>(ListingRequest request, string? personId = null, CancellationToken cancellationToken = default) where T : Entity
    {
        var (field, descending) = typeof(T).Name switch
        {
            nameof(AuditEntry) => ("at", true),
            nameof(CleanupBatch) or nameof(KeepRequest) or nameof(ReportDelivery) => ("createdAt", true),
            nameof(Protection) => ("name", false),
            nameof(LocalAccount) => ("username", false),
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
        command.CommandText = $"""
            SELECT {json} AS document,{cursor.Columns} FROM documents WHERE type='{typeof(T).Name}' AND {cursor.Predicate(command)}
            {(personId is null ? "" : "AND json_extract(json,'$.personId')=$person")}
            AND ($status IS NULL OR json_extract(json,'$.status')=$status)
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
}
