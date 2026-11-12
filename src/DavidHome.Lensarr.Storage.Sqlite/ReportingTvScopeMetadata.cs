using System.Text.Json;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

internal static class ReportingTvScopeMetadata
{
    internal static TvScopeRow Read(SqliteDataReader reader) => new(reader.GetString(reader.GetOrdinal("id")), reader.GetString(reader.GetOrdinal("root")),
        reader["parent"] as string, (string)reader["kind"], (string)reader["display"],
        JsonSerializer.Deserialize<CatalogTitle>((string)reader["json"], ModelJson.Options)!,
        Convert.ToInt32(reader["episodes"]), Convert.ToInt32(reader["copies"]), Convert.ToInt32(reader["known"]) != 0);

    internal static async Task<TvScopeRow> RequireAsync(SqliteConnection connection, SqliteTransaction transaction,
        string root, string scope, ListingRequest request, CancellationToken ct)
    {
        if (request.TitleKey is not null && request.TitleKey != root)
        {
            throw new ReportingException("Scope not found.", 404);
        }
        await using var command = ReportingDb.Command(connection, transaction,
            "SELECT * FROM reporting_tv_discovery WHERE id=$scope AND root=$root", ("$scope", scope), ("$root", root));
        TvScopeRow row;
        await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                throw new ReportingException("Scope not found.", 404);
            }
            row = Read(reader);
        }
        if (request.SourceItemId is not null || request.MediaServerId is not null)
        {
            await using var selected = ReportingDb.Command(connection, transaction, """
                SELECT EXISTS(SELECT 1 FROM reporting_tv_sources s WHERE s.root=$root
                  AND ($scope=$root OR EXISTS(SELECT 1 FROM reporting_tv_members m WHERE m.node=$scope AND m.source=s.id))
                  AND ($source IS NULL OR s.id=$source) AND ($server IS NULL OR s.connection=$server))
                """, ("$root", root), ("$scope", scope), ("$source", request.SourceItemId), ("$server", request.MediaServerId));
            if (Convert.ToInt32(await selected.ExecuteScalarAsync(ct).ConfigureAwait(false)) == 0)
            {
                throw new ReportingException("Scope or source copy not found.", 404);
            }
        }
        return row;
    }

    internal static async Task<Dictionary<string, TvScopeRow>> ContextAsync(SqliteConnection connection, SqliteTransaction transaction,
        IEnumerable<TvScopeRow> rows, CancellationToken ct)
    {
        var keys = rows.SelectMany(row => new[] { row.Key, row.Root, row.Parent }).OfType<string>().Distinct().ToArray();
        await using var command = ReportingDb.Command(connection, transaction,
            "SELECT * FROM reporting_tv_discovery WHERE id IN (SELECT value FROM json_each($keys))", ("$keys", JsonSerializer.Serialize(keys)));
        var result = new Dictionary<string, TvScopeRow>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var row = Read(reader);
            result[row.Key] = row;
        }
        return result;
    }

    internal static TvScopeContext[] Parents(TvScopeRow row, IReadOnlyDictionary<string, TvScopeRow> contexts)
    {
        if (row.Key == row.Root)
        {
            return [];
        }
        var parents = new List<TvScopeContext>();
        if (contexts.TryGetValue(row.Root, out var root))
        {
            parents.Add(root.Context);
        }
        if (row.Parent is not null && row.Parent != row.Root && contexts.TryGetValue(row.Parent, out var parent))
        {
            parents.Add(parent.Context);
        }
        return [.. parents];
    }

    internal static async Task<Dictionary<string, TitleMetrics>> MetricsAsync(SqliteConnection connection, SqliteTransaction transaction,
        TvScopeRow[] rows, ListingRequest request, CleanupPolicy? policy, ListingCursor cursor, CancellationToken ct)
    {
        var children = rows.Where(row => row.Key != row.Root).ToArray();
        var metrics = await ReportingTvMetrics.ReadAsync(connection, transaction, children.Select(row => row.Key).ToArray(), request, policy, cursor, ct).ConfigureAwait(false);
        foreach (var row in children)
        {
            metrics[row.Key] = metrics[row.Key] with
            {
                Item = row.Item with { Sources = [], EpisodeCount = row.EpisodeCount, EstimatedBytes = metrics[row.Key].Item.EstimatedBytes }
            };
        }
        var roots = rows.Where(row => row.Key == row.Root).ToArray();
        if (roots.Length > 0)
        {
            var rootMetrics = await ReportingTvRootMetrics.ReadAsync(connection, transaction, roots.Select(row => row.Item).ToArray(), request, cursor, ct, policy).ConfigureAwait(false);
            foreach (var row in roots)
            {
                metrics[row.Key] = rootMetrics[row.Key] with { Item = rootMetrics[row.Key].Item with { EpisodeCount = row.EpisodeCount } };
            }
        }
        if (request.SourceItemId is not null || request.MediaServerId is not null || policy?.LibraryIds is { Length: > 0 })
        {
            var counts = await CountsAsync(connection, transaction, rows, request, policy, ct).ConfigureAwait(false);
            foreach (var row in rows)
            {
                metrics[row.Key] = metrics[row.Key] with { Item = metrics[row.Key].Item with { EpisodeCount = counts[row.Key].Episodes } };
            }
        }
        return metrics;
    }

    internal static async Task<Dictionary<string, (int Episodes, int Sources, bool Known)>> CountsAsync(SqliteConnection connection,
        SqliteTransaction transaction, TvScopeRow[] rows, ListingRequest request, CleanupPolicy? policy, CancellationToken ct)
    {
        var counts = rows.ToDictionary(row => row.Key, row => (Episodes: row.EpisodeCount, Sources: row.SourceCount, Known: row.Known));
        if (request.SourceItemId is null && request.MediaServerId is null && policy?.LibraryIds is not { Length: > 0 })
        {
            return counts;
        }
        await using var command = ReportingDb.Command(connection, transaction, """
            SELECT n.id,n.kind,count(DISTINCT s.member),count(*),min(s.season>=0 AND s.episode>0)
            FROM json_each($keys) k JOIN reporting_tv_discovery n ON n.id=k.value JOIN reporting_tv_sources s ON s.root=n.root
              AND (n.level=0 OR EXISTS(SELECT 1 FROM reporting_tv_members m WHERE m.node=n.id AND m.source=s.id))
            WHERE ($source IS NULL OR s.id=$source) AND ($server IS NULL OR s.connection=$server)
              AND ($libraries='[]' OR s.library IN (SELECT value FROM json_each($libraries))) GROUP BY n.id
            """, ("$keys", JsonSerializer.Serialize(rows.Select(row => row.Key))), ("$source", request.SourceItemId),
            ("$server", request.MediaServerId), ("$libraries", JsonSerializer.Serialize(policy?.LibraryIds ?? [])));
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            counts[reader.GetString(0)] = (reader.GetString(1) == "movie" ? 0 : reader.GetInt32(2), reader.GetInt32(3), reader.GetInt32(4) != 0);
        }
        return counts;
    }
}
