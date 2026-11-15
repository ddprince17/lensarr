using System.Globalization;
using System.Text.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

internal static class ReportingTvCatalog
{
    internal const string FactsSql = """
            UPDATE reporting_tv_sources AS s SET
              recorded=coalesce((SELECT sum(t.title_plays)+sum(t.native) FROM reporting_totals t WHERE t.server=s.connection AND t.item=s.external),0),
              provider=(SELECT sum(json_extract(u.json,'$.playCount')) FROM documents u WHERE u.type='UsageCounter'
                AND json_extract(u.json,'$.connectionId')=+s.connection AND json_extract(u.json,'$.externalItemId')=+s.external),
              resume=coalesce((SELECT max(json_extract(u.json,'$.hasResumePosition')) FROM documents u WHERE u.type='UsageCounter'
                AND json_extract(u.json,'$.connectionId')=+s.connection AND json_extract(u.json,'$.externalItemId')=+s.external),0),
              last=max(coalesce((SELECT max(h.last) FROM reporting_history h WHERE h.server=s.connection AND h.item=s.external),-1e100),
                coalesce((SELECT max(julianday(json_extract(u.json,'$.lastPlayedAt'))) FROM documents u
                  WHERE u.type='UsageCounter' AND json_extract(u.json,'$.connectionId')=+s.connection AND json_extract(u.json,'$.externalItemId')=+s.external),-1e100))
            WHERE $roots IS NULL OR root IN (SELECT value FROM json_each($roots));
            UPDATE reporting_tv_nodes AS n SET
              recorded=coalesce((SELECT sum(s.recorded) FROM reporting_tv_members m JOIN reporting_tv_sources s ON s.id=m.source WHERE m.node=n.id),0),
              last=coalesce((SELECT max(s.last) FROM reporting_tv_members m JOIN reporting_tv_sources s ON s.id=m.source WHERE m.node=n.id),-1e100)
            WHERE $roots IS NULL OR root IN (SELECT value FROM json_each($roots));
            """;

    internal static async Task RemoveAsync(SqliteConnection connection, SqliteTransaction transaction, string root, CancellationToken ct)
    {
        await ReportingTvDiscoveryProjection.RemoveAsync(connection, transaction, root, ct).ConfigureAwait(false);
        await ReportingDb.ExecuteAsync(connection, transaction, """
            DELETE FROM reporting_tv_members WHERE node IN (SELECT id FROM reporting_tv_nodes WHERE root=$root);
            DELETE FROM reporting_tv_nodes WHERE root=$root;
            DELETE FROM reporting_tv_sources WHERE root=$root;
            DELETE FROM reporting_tv_files WHERE root=$root;
            """, ct, ("$root", root)).ConfigureAwait(false);
    }

    internal static async Task RefreshAsync(SqliteConnection connection, SqliteTransaction transaction, CatalogTitle root,
        SourceItem[] inventory, Connection[] connections, CancellationToken ct)
    {
        await ReportingCleanupInventory.RefreshAsync(connection, transaction, root, connections, ct).ConfigureAwait(false);
        await RemoveAsync(connection, transaction, root.Key, ct).ConfigureAwait(false);
        if (root.Kind != MediaKind.Series)
        {
            await ReportingTvDiscoveryProjection.RefreshAsync(connection, transaction, root, inventory, connections, ct).ConfigureAwait(false);
            return;
        }
        var map = connections.ToDictionary(c => c.Id);
        var available = inventory.Where(s => s.Available).ToArray();
        var leaves = available.Where(s => s.Kind == MediaKind.Episode && map.TryGetValue(s.ConnectionId, out var c) && c.Enabled).ToArray();
        var identity = new TitleAssetIdentity(root.Key, leaves, map);
        var leafIds = leaves.Select(s => s.Id).ToHashSet();
        foreach (var source in available)
        {
            for (var index = 0; index < source.Files.Count; index++)
            {
                var file = source.Files[index];
                var asset = leafIds.Contains(source.Id) ? identity.Key(source, file, out _) : AssetIdentity.Key(map[source.ConnectionId], file, out _);
                await ReportingDb.ExecuteAsync(connection, transaction,
                    "INSERT OR REPLACE INTO reporting_tv_files(root,source,file_index,path,asset,size) VALUES($root,$source,$index,$path,$asset,$size)", ct,
                    ("$root", root.Key), ("$source", source.Id), ("$index", index), ("$path", file.Path.Replace('\\', '/')),
                    ("$asset", asset), ("$size", file.SizeBytes)).ConfigureAwait(false);
            }
        }
        foreach (var source in leaves)
        {
            await ReportingDb.ExecuteAsync(connection, transaction, """
                INSERT OR REPLACE INTO reporting_tv_sources(id,root,connection,external,library,season,episode,member,json)
                VALUES($id,$root,$connection,$external,$library,$season,$episode,$member,$json)
                """, ct, ("$id", source.Id), ("$root", root.Key), ("$connection", source.ConnectionId), ("$external", source.ExternalId),
                ("$library", source.ConnectionId + ":" + source.LibraryId), ("$season", Number(source.SeasonNumber)),
                ("$episode", Number(source.EpisodeNumber)), ("$member", Member(source)),
                ("$json", JsonSerializer.Serialize(source with { Files = [] }, ModelJson.Options))).ConfigureAwait(false);
        }
        foreach (var season in leaves.GroupBy(s => Number(s.SeasonNumber)))
        {
            await AddNodeAsync(connection, transaction, root, season.ToArray(), false, identity, ct).ConfigureAwait(false);
        }
        foreach (var episode in leaves.GroupBy(Member))
        {
            await AddNodeAsync(connection, transaction, root, episode.ToArray(), true, identity, ct).ConfigureAwait(false);
        }
        await ReportingTvDiscoveryProjection.RefreshAsync(connection, transaction, root, inventory, connections, ct).ConfigureAwait(false);
    }

    private static async Task AddNodeAsync(SqliteConnection connection, SqliteTransaction transaction, CatalogTitle root,
        SourceItem[] members, bool episode, TitleAssetIdentity identity, CancellationToken ct)
    {
        var first = members[0];
        var season = Number(first.SeasonNumber);
        var number = episode ? Number(first.EpisodeNumber) : -1;
        var known = season >= 0 && members.All(s => s.EpisodeNumber is > 0);
        var key = season >= 0 && (!episode || known) ? CleanupScopes.Key(root.Key, season, episode ? number : null) : root.Key + "~unmapped~" + (episode ? first.Id : "season:" + season);
        var label = season < 0 ? "Season not provided" : season == 0 ? "Specials" : "Season " + season;
        var assets = members.SelectMany(s => s.Files.Select(f => (Key: identity.Key(s, f, out _), f.SizeBytes))).GroupBy(f => f.Key).ToArray();
        var scope = root with
        {
            Key = key,
            ParentTitleKey = root.Key,
            ScopeKind = episode ? CleanupScopeKind.Episode : CleanupScopeKind.Season,
            SeasonNumber = season < 0 ? null : season,
            EpisodeNumber = number < 0 ? null : number,
            EpisodeCount = members.Select(Member).Distinct().Count(),
            Title = episode ? first.Title : label,
            Sources = [.. root.Sources.Select(s => s with { Files = [] })],
            Leaves = [],
            ParentSources = [],
            AssetKeys = [],
            FileReferenceKeys = [],
            Fingerprint = "",
            ScopeReasons = [],
            FirstObservedAt = members.Min(s => s.FirstObservedAt),
            LatestAddedAt = members.Max(s => s.SourceAddedAt ?? s.FirstObservedAt),
            EstimatedBytes = assets.Length == 0 || assets.Any(g => g.All(f => f.SizeBytes is null)) ? null : assets.Sum(g => g.Max(f => f.SizeBytes ?? 0))
        };
        await ReportingDb.ExecuteAsync(connection, transaction, """
            INSERT INTO reporting_tv_nodes(id,root,kind,season,episode,member,name,root_name,search,json,episodes,copies,known)
            VALUES($id,$root,$kind,$season,$episode,$member,$name,$rootName,$search,$json,$episodes,$copies,$known)
            """, ct, ("$id", key), ("$root", root.Key), ("$kind", episode ? "episode" : "season"), ("$season", season), ("$episode", number),
            ("$member", episode ? Member(first) : season.ToString(CultureInfo.InvariantCulture)), ("$name", scope.Title.ToUpperInvariant()),
            ("$rootName", root.Title.ToUpperInvariant()), ("$search", (root.Title + " " + label + " " + string.Join(' ', members.Select(s => s.Title).Distinct())).ToUpperInvariant()),
            ("$json", JsonSerializer.Serialize(scope, ModelJson.Options)), ("$episodes", scope.EpisodeCount), ("$copies", members.Length), ("$known", known)).ConfigureAwait(false);
        foreach (var source in members)
        {
            await ReportingDb.ExecuteAsync(connection, transaction, "INSERT INTO reporting_tv_members(node,source) VALUES($node,$source)", ct,
                ("$node", key), ("$source", source.Id)).ConfigureAwait(false);
        }
    }

    internal static async Task EnsureAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken ct)
    {
        await using var command = ReportingDb.Command(connection, transaction,
            "SELECT t.ready,d.ready,i.ready FROM reporting_tv_state t JOIN reporting_tv_discovery_state d ON d.id=t.id JOIN reporting_cleanup_inventory_ready i ON i.id=t.id WHERE t.id=1");
        bool tvReady;
        bool discoveryReady;
        bool inventoryReady;
        await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            await reader.ReadAsync(ct).ConfigureAwait(false);
            tvReady = reader.GetInt32(0) != 0;
            discoveryReady = reader.GetInt32(1) != 0;
            inventoryReady = reader.GetInt32(2) != 0;
        }
        if (!tvReady)
        {
            await RebuildAsync(connection, transaction, ct).ConfigureAwait(false);
            await ReportingDb.ExecuteAsync(connection, transaction, "UPDATE reporting_tv_state SET ready=1 WHERE id=1", ct).ConfigureAwait(false);
        }
        if (!discoveryReady)
        {
            await ReportingTvDiscoveryProjection.EnsureAsync(connection, transaction, ct).ConfigureAwait(false);
        }
        if (!inventoryReady)
        {
            await ReportingCleanupInventory.EnsureAsync(connection, transaction, ct).ConfigureAwait(false);
        }
    }

    internal static async Task RebuildAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken ct)
    {
        // Initialize the transactionally maintained current-catalog index, including fresh databases.
        // It neither changes historical documents nor implements versioned compatibility.
        await ReportingDb.ExecuteAsync(connection, transaction, """
            DELETE FROM reporting_tv_members; DELETE FROM reporting_tv_nodes; DELETE FROM reporting_tv_sources; DELETE FROM reporting_tv_files;
            """, ct).ConfigureAwait(false);
        var connections = await ReportingDb.ReadAsync<Connection>(connection, transaction, "SELECT json FROM documents WHERE type='Connection'", ct).ConfigureAwait(false);
        var after = "";
        while (true)
        {
            var roots = await ReportingDb.ReadAsync<CatalogTitle>(connection, transaction,
                "SELECT json FROM reporting_titles WHERE kind='series' AND id>$after ORDER BY id LIMIT 128", ct, ("$after", after)).ConfigureAwait(false);
            if (roots.Length == 0)
            {
                break;
            }
            foreach (var root in roots)
            {
                var sources = await ReportingDb.ReadAsync<SourceItem>(connection, transaction, """
                    SELECT s.json FROM reporting_items i JOIN documents s ON s.type='SourceItem' AND s.id=i.id WHERE i.title=$root ORDER BY i.id
                    """, ct, ("$root", root.Key)).ConfigureAwait(false);
                await RefreshAsync(connection, transaction, root, sources, connections, ct).ConfigureAwait(false);
            }
            after = roots[^1].Key;
        }
        await RefreshFactsAsync(connection, transaction, null, ct).ConfigureAwait(false);
        await AdvanceAsync(connection, transaction, ct).ConfigureAwait(false);
    }

    internal static async Task RefreshFactsAsync(SqliteConnection connection, SqliteTransaction transaction, string[]? roots, CancellationToken ct)
    {
        using var activity = ReportingActivity.Source.StartActivity("reporting.tv-facts");
        // Canonical counter identifiers are JSON strings. Remove the outer TEXT
        // column affinity so SQLite can seek the JSON expression index without
        // coercing the indexed expression (including numeric-looking identifiers).
        await ReportingDb.ExecuteAsync(connection, transaction, FactsSql, ct, ("$roots", roots is null ? null : JsonSerializer.Serialize(roots))).ConfigureAwait(false);
        await ReportingTvDiscoveryProjection.RefreshFactsAsync(connection, transaction, roots, ct).ConfigureAwait(false);
    }

    internal static Task AdvanceAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken ct) =>
        ReportingDb.ExecuteAsync(connection, transaction, "UPDATE reporting_tv_state SET revision=revision+1 WHERE id=1", ct);

    internal static async Task<string> RevisionAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken ct)
    {
        await using var command = ReportingDb.Command(connection, transaction, "SELECT revision FROM reporting_tv_state WHERE id=1");
        return Convert.ToInt64(await command.ExecuteScalarAsync(ct).ConfigureAwait(false)).ToString("X16", CultureInfo.InvariantCulture);
    }

    private static int Number(int? number) => number is >= 0 ? number.Value : -1;
    private static string Member(SourceItem source) => source.SeasonNumber is >= 0 && source.EpisodeNumber is > 0 ?
        source.SeasonNumber.Value.ToString(CultureInfo.InvariantCulture) + ":" + source.EpisodeNumber.Value.ToString(CultureInfo.InvariantCulture) : source.Id;
}
