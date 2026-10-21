using System.Text.Json;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.MediaLibrary.Reporting.Storage.Sqlite;

internal static class ReportingCleanup
{
    internal static async Task<CursorPage<CleanupCandidate>> ReadAsync(string connectionString, CleanupPolicy policy, ListingRequest request, CancellationToken ct)
    {
        CleanupService.Validate(policy);
        if (request.Days is not null)
        {
            throw new ReportingException("Cleanup uses all retained playback history.");
        }

        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await ReportingDb.ConfigureAsync(connection, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        var scope = "cleanup:" + JsonSerializer.Serialize(policy, ModelJson.Options);
        ListingOrder[] order = [new("last"), new("coalesce(size,-1)", true), new("id")];
        var cursor = new ListingCursor(request, scope, order);
        var connections = await ReportingDb.ReadAsync<Connection>(connection, transaction, "SELECT json FROM documents WHERE type='Connection'", ct).ConfigureAwait(false);
        var settings = (await ReportingDb.ReadAsync<AppSettings>(connection, transaction,
            "SELECT json FROM documents WHERE type='AppSettings' AND id='settings'", ct).ConfigureAwait(false)).SingleOrDefault() ?? new();
        var items = new List<CleanupCandidate>(request.PageSize);
        string? boundary = null;
        var more = false;
        // Eligibility and reason search can require scanning additional metadata rows. The scan is keyset-batched;
        // it never loads the catalog/history into memory, and stops at one matching look-ahead row.
        while (true)
        {
            var page = await SqliteReportingQueries.TitlesPageAsync(connection, transaction,
                request with
                {
                    PageSize = 100,
                    Search = null
                }, cursor, ct).ConfigureAwait(false);
            foreach (var metric in page.Items)
            {
                var title = metric.Item;
                if (!policy.Kinds.Contains(title.Kind) || policy.LibraryIds.Length > 0 && !policy.LibraryIds.Intersect(title.LibraryIds).Any())
                {
                    continue;
                }

                var protections = await ReportingDb.ReadAsync<Protection>(connection, transaction, """
                    SELECT d.json FROM reporting_protections p JOIN documents d ON d.type='Protection' AND d.id=p.rule WHERE p.title=$id
                    """, ct, ("$id", title.Key)).ConfigureAwait(false);
                var keys = JsonSerializer.Serialize(title.Aliases.Append(title.Key));
                var keep = await ReportingDb.ReadAsync<KeepRequest>(connection, transaction, """
                    SELECT json FROM documents WHERE type='KeepRequest' AND json_extract(json,'$.status')='pending'
                      AND json_extract(json,'$.itemKey') IN (SELECT value FROM json_each($keys))
                    """, ct, ("$keys", keys)).ConfigureAwait(false);
                var uncertain = (await ReportingDb.KeysAsync(connection, transaction,
                    "SELECT DISTINCT item FROM reporting_uncertain WHERE item IN (SELECT value FROM json_each($keys))", ct, ("$keys", keys)).ConfigureAwait(false)).ToHashSet();
                var duplicates = await ReportingDb.KeysAsync(connection, transaction, """
                    SELECT a.asset FROM reporting_assets a WHERE a.title=$id AND EXISTS(SELECT 1 FROM reporting_assets b WHERE b.asset=a.asset AND b.title<>a.title) LIMIT 1
                    """, ct, ("$id", title.Key)).ConfigureAwait(false);
                await using var overlap = ReportingDb.Command(connection, transaction, "SELECT partial_overlap FROM reporting_titles WHERE id=$id", ("$id", title.Key));
                var partial = Convert.ToInt32(await overlap.ExecuteScalarAsync(ct).ConfigureAwait(false)) != 0;
                var assessed = CleanupService.Assess(metric with
                {
                    Item = title with
                    {
                        AssetKeys = duplicates
                    }
                }, connections, protections,
                    settings, policy, keep, cursor.AsOf, [.. duplicates], uncertain, partial);
                var search = request.Search?.Trim();
                if (!request.ShowBlocked && !assessed.Eligible || !string.IsNullOrEmpty(search) &&
                    !string.Join(' ', new[] { title.Title, title.Year?.ToString(), title.Kind.ToString() }.Concat(assessed.Reasons).Concat(assessed.Warnings))
                        .Contains(search, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (items.Count == request.PageSize)
                {
                    more = true;
                    break;
                }
                items.Add(assessed);
                boundary = cursor.Encode([metric.LastPlayedAt is { } last ? ReportingDb.Date(last) : -1e100, title.EstimatedBytes ?? -1, title.Key]);
            }
            if (more || !page.HasMore)
            {
                break;
            }

            cursor = new ListingCursor(request with
            {
                Cursor = page.NextCursor
            }, scope, order);
        }
        return new([.. items], more, more ? boundary : null, request.PageSize);
    }
}
