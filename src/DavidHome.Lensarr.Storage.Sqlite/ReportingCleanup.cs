using System.Text.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

internal static class ReportingCleanup
{
    internal static async Task<CleanupSummary> SummarizeAsync(SqliteConnection connection, SqliteTransaction transaction,
        Connection[] connections, AppSettings settings, DateTimeOffset now, CancellationToken ct)
    {
        var policy = new CleanupPolicy();
        var request = new ListingRequest();
        var cursor = new ListingCursor(request, "dashboard-cleanup", [new("id")], now);
        await using var command = ReportingDb.Command(connection, transaction, "WITH " + ReportingSql.Period + ReportingSql.Titles + """
            SELECT * FROM metrics m WHERE m.last<=$inactive AND ($never OR m.last>=0) AND m.resume=0 AND m.partial_overlap=0
              AND json_extract(m.json,'$.sharedAssetsVerified')=1
              AND NOT EXISTS(SELECT 1 FROM reporting_protections p JOIN documents d ON d.type='Protection' AND d.id=p.rule
                WHERE p.title=m.id AND (json_extract(d.json,'$.expiresAt') IS NULL OR julianday(json_extract(d.json,'$.expiresAt'))>$now))
              AND NOT EXISTS(SELECT 1 FROM documents k WHERE k.type='KeepRequest' AND json_extract(k.json,'$.status')='pending'
                AND json_extract(k.json,'$.itemKey') IN (SELECT value FROM json_each(m.json,'$.aliases') UNION ALL SELECT m.id))
              AND NOT EXISTS(SELECT 1 FROM reporting_uncertain u
                WHERE u.item IN (SELECT value FROM json_each(m.json,'$.aliases') UNION ALL SELECT m.id))
              AND NOT EXISTS(SELECT 1 FROM reporting_assets a JOIN reporting_assets b ON b.asset=a.asset AND b.title<>a.title WHERE a.title=m.id)
              AND coalesce((SELECT ready FROM cleanup_plan_index WHERE id=1 AND version=1),0)=1
              AND NOT EXISTS(SELECT 1 FROM cleanup_plan_scopes o WHERE o.root IN (SELECT m.id UNION SELECT value FROM json_each(m.json,'$.aliases')))
              AND NOT EXISTS(SELECT 1 FROM reporting_assets a JOIN cleanup_plan_resources r ON r.kind='file' AND r.key=a.asset WHERE a.title=m.id)
            """, ("$inactive", ReportingDb.Date(now.AddDays(-policy.InactiveDays))), ("$now", ReportingDb.Date(now)), ("$never", policy.IncludeNeverPlayed));
        cursor.AddPeriod(command, request);
        var count = 0;
        long bytes = 0;
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();
            var metric = SqliteReportingQueries.ReadTitle(reader);
            if (!policy.Kinds.Contains(metric.Item.Kind))
            {
                continue;
            }
            // Indexed vetoes above are identical to the preview checks. Keep the shared age,
            // history-health, source-deletion and file-identity assessment for remaining candidates.
            if (CleanupService.Assess(metric, connections, [], settings, policy, [], now, []).Eligible)
            {
                count++;
                bytes += metric.Item.EstimatedBytes ?? 0;
            }
        }
        return new() { EligibleTitles = count, EstimatedBytes = bytes };
    }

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
            var ownership = await ReportingCleanupOwnership.ReadAsync(connection, transaction,
                page.Items.Select(metric => metric.Item.Key).ToArray(), ct, policy.LibraryIds).ConfigureAwait(false);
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
                if (ownership.TryGetValue(title.Key, out var conflict))
                {
                    assessed = assessed with
                    {
                        Eligible = false,
                        ActivePlan = conflict,
                        Reasons = [.. assessed.Reasons,
                        conflict.IndexReady ? "This scope already belongs to an active cleanup plan." : "Existing plan ownership is still being indexed."]
                    };
                }
                var search = request.Search?.Trim();
                if (!request.ShowBlocked && !assessed.Eligible && !(request.IncludeSeriesParents && title.Kind == MediaKind.Series && assessed.Eligibility.PolicyEligible != false) || !string.IsNullOrEmpty(search) &&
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
