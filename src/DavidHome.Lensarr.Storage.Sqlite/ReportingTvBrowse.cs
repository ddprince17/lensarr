using System.Text.Json;
using System.Text;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

internal static class ReportingTvBrowse
{
    private const string Filter = """
        kind=$kind
        AND ($libraries='[]' OR EXISTS(SELECT 1 FROM reporting_tv_members m JOIN reporting_tv_sources s ON s.id=m.source
          WHERE m.node=n.id AND s.library IN (SELECT value FROM json_each($libraries))))
        """;

    internal static async Task<TvBrowsePage> ReadAsync(SqliteConnection connection, SqliteTransaction transaction, string view, string? season,
        ListingRequest request, CleanupPolicy? policy, CancellationToken ct)
    {
        if (view is not ("seasons" or "episodes"))
        {
            throw new ReportingException("Choose seasons or episodes.");
        }
        if (policy is not null)
        {
            CleanupService.Validate(policy);
            if (request.Days is not null)
            {
                throw new ReportingException("Cleanup uses all retained playback evidence.");
            }
        }
        if (policy is not null)
        {
            var discovered = await ReportingTvDiscovery.ReadAsync(connection, transaction, view, request, policy, ct, season).ConfigureAwait(false);
            var rows = discovered.Items.Select(hit => new TvBrowseNode
            {
                Key = hit.Key,
                Kind = hit.Kind == "season" ? CleanupScopeKind.Season : CleanupScopeKind.Episode,
                Root = hit.Root,
                Metrics = hit.Item,
                EpisodeCount = hit.EpisodeCount,
                SourceCount = hit.SourceCount,
                NumberingKnown = hit.CanReviewReason != "numbering-unavailable",
                CanReview = hit.CanReview,
                CanReviewReason = hit.CanReviewReason,
                Eligibility = hit.Eligibility
            }).ToArray();
            return new(rows, discovered.HasMore, discovered.NextCursor, discovered.PageSize, discovered.TotalCount, discovered.Revision);
        }
        var seasonNumber = season is null ? (int?)null : season == "unknown" ? -1 : int.TryParse(season, out var number) && number >= 0 ? number :
            throw new ReportingException("Choose a nonnegative season or unknown.");
        var revision = await ReportingTvCatalog.RevisionAsync(connection, transaction, ct).ConfigureAwait(false);
        var order = Order(request.Sort, request.TitleKey is not null);
        var scope = view + ":" + season + ":" + JsonSerializer.Serialize(policy, ModelJson.Options);
        var cursor = ReportingTvCursor.Create(request, scope, order, revision);
        var search = request.Search?.Trim().ToUpperInvariant() ?? "";
        var matching = Filter + (request.TitleKey is null ? "" : " AND root=$root") + (seasonNumber is null ? "" : " AND season=$season") + (search.EnumerateRunes().Take(3).Count() == 3 ? " AND rowid IN (SELECT rowid FROM reporting_tv_search WHERE reporting_tv_search MATCH $match)" :
            " AND ($search='' OR instr(search,$search)>0)");
        var fields = "n.*";
        // The unfiltered common path uses the persistent order indexes. Library-filtered
        // ordering reads only compact current-source facts, never retained history.
        if (policy?.LibraryIds.Length > 0)
        {
            fields = "n.id,n.root,n.kind,n.season,n.episode,n.member,n.name,n.root_name,n.search,n.json,n.episodes,n.copies,n.known," +
                "coalesce((SELECT sum(s.recorded) FROM reporting_tv_members m JOIN reporting_tv_sources s ON s.id=m.source WHERE m.node=n.id AND s.library IN (SELECT value FROM json_each($libraries))),0) recorded," +
                "coalesce((SELECT max(s.last) FROM reporting_tv_members m JOIN reporting_tv_sources s ON s.id=m.source WHERE m.node=n.id AND s.library IN (SELECT value FROM json_each($libraries))),-1e100) last";
        }
        await using var command = ReportingDb.Command(connection, transaction, "");
        command.CommandText = $"WITH nodes AS (SELECT {fields} FROM reporting_tv_nodes n WHERE {matching}) " +
            $"SELECT *,{cursor.Columns} FROM nodes WHERE {cursor.Predicate(command)} ORDER BY {cursor.OrderBy} LIMIT $limit";
        Parameters(command, request, policy, view, seasonNumber, search);
        cursor.AddPeriod(command, request);
        var page = await SqliteReportingQueries.PageAsync(command, request, cursor,
            reader => JsonSerializer.Deserialize<CatalogTitle>((string)reader["json"], ModelJson.Options)!, ct).ConfigureAwait(false);
        var keys = page.Items.Select(item => item.Key).ToArray();
        var metadata = new Dictionary<string, (int Count, int Copies, bool Known)>();
        if (keys.Length > 0)
        {
            await using var counts = ReportingDb.Command(connection, transaction, """
                SELECT m.node,count(DISTINCT s.member),count(*),min(s.season>=0 AND s.episode>0)
                FROM json_each($nodes) n JOIN reporting_tv_members m ON m.node=n.value JOIN reporting_tv_sources s ON s.id=m.source
                WHERE ($libraries='[]' OR s.library IN (SELECT value FROM json_each($libraries))) GROUP BY m.node
                """, ("$nodes", JsonSerializer.Serialize(keys)), ("$libraries", JsonSerializer.Serialize(policy?.LibraryIds ?? [])));
            await using var reader = await counts.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                metadata[reader.GetString(0)] = (reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(3) != 0);
            }
        }
        var metrics = await ReportingTvMetrics.ReadAsync(connection, transaction, keys, request, policy, cursor, ct).ConfigureAwait(false);
        var roots = await ReportingDb.ReadAsync<CatalogTitle>(connection, transaction,
            "SELECT json FROM reporting_titles WHERE id IN (SELECT value FROM json_each($roots))", ct,
            ("$roots", JsonSerializer.Serialize(page.Items.Select(item => item.ParentTitleKey).Distinct()))).ConfigureAwait(false);
        var rootMap = roots.ToDictionary(root => root.Key);
        var rootMetrics = await ReportingTvRootMetrics.ReadAsync(connection, transaction, roots, request, cursor, ct).ConfigureAwait(false);
        var totalSql = request.TitleKey is null && search.Length == 0 && policy?.LibraryIds is not { Length: > 0 } ?
            "SELECT coalesce(sum(total),0) FROM reporting_tv_counts WHERE kind=$kind AND ($season IS NULL OR season=$season)" :
            "SELECT count(*) FROM reporting_tv_nodes n WHERE " + matching;
        await using var total = ReportingDb.Command(connection, transaction, totalSql);
        Parameters(total, request, policy, view, seasonNumber, search);
        var totalCount = Convert.ToInt64(await total.ExecuteScalarAsync(ct).ConfigureAwait(false));
        var items = page.Items.Select(item =>
        {
            var count = metadata[item.Key];
            var reason = !count.Known ? "numbering-unavailable" : count.Copies > CleanupScopes.EpisodeLimit || count.Count > CleanupScopes.EpisodeLimit ? "selection-limit" : null;
            var facts = metrics[item.Key];
            return new TvBrowseNode
            {
                Key = item.Key,
                Kind = item.ScopeKind,
                Root = rootMetrics.GetValueOrDefault(item.ParentTitleKey!) ?? new() { Item = rootMap[item.ParentTitleKey!] },
                Metrics = facts with { Item = item with { EpisodeCount = count.Count, EstimatedBytes = facts.Item.EstimatedBytes } },
                EpisodeCount = count.Count,
                SourceCount = count.Copies,
                NumberingKnown = count.Known,
                CanReview = reason is null,
                CanReviewReason = reason
            };
        }).ToArray();
        return new(items, page.HasMore, ReportingTvCursor.Encode(page.NextCursor, revision), page.PageSize, totalCount, revision);
    }

    private static ListingOrder[] Order(string? sort, bool scoped)
    {
        ListingOrder[] identity = scoped ? [new("season"), new("episode"), new("id")] : [new("root_name"), new("root"), new("season"), new("episode"), new("id")];
        return sort switch
        {
            null or "title" => identity,
            "recent" => [new("last", true), .. identity],
            "most" => [new("recorded", true), .. identity],
            "least" => [new("recorded"), .. identity],
            _ => throw new ReportingException("Choose title, recent, most or least TV ordering.")
        };
    }

    private static void Parameters(SqliteCommand command, ListingRequest request, CleanupPolicy? policy, string view, int? season, string search)
    {
        command.Parameters.AddWithValue("$kind", view == "seasons" ? "season" : "episode");
        command.Parameters.AddWithValue("$root", (object?)request.TitleKey ?? DBNull.Value);
        command.Parameters.AddWithValue("$season", (object?)season ?? DBNull.Value);
        command.Parameters.AddWithValue("$libraries", JsonSerializer.Serialize(policy?.LibraryIds ?? []));
        command.Parameters.AddWithValue("$search", search);
        command.Parameters.AddWithValue("$match", "\"" + search.Replace("\"", "\"\"") + "\"");
    }
}
