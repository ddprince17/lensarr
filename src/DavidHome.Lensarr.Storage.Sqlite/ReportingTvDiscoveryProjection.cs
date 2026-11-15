using System.Globalization;
using System.Text.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

internal static class ReportingTvDiscoveryProjection
{
    internal static Task RemoveAsync(SqliteConnection connection, SqliteTransaction transaction, string root, CancellationToken ct) =>
        ReportingDb.ExecuteAsync(connection, transaction, "DELETE FROM reporting_protections WHERE title IN (SELECT id FROM reporting_tv_discovery WHERE root=$root); DELETE FROM reporting_tv_discovery WHERE root=$root; DELETE FROM reporting_tv_artwork WHERE root=$root; DELETE FROM reporting_tv_root_sources WHERE root=$root; DELETE FROM reporting_tv_history_sources WHERE root=$root", ct, ("$root", root));

    internal static async Task RefreshAsync(SqliteConnection connection, SqliteTransaction transaction, CatalogTitle root,
        SourceItem[] inventory, Connection[] connections, CancellationToken ct)
    {
        await RemoveAsync(connection, transaction, root.Key, ct).ConfigureAwait(false);
        foreach (var source in root.Sources)
        {
            await ReportingDb.ExecuteAsync(connection, transaction,
                "INSERT OR REPLACE INTO reporting_tv_root_sources(id,root,connection,external,library) VALUES($id,$root,$connection,$external,$library)", ct,
                ("$id", source.Id), ("$root", root.Key), ("$connection", source.ConnectionId), ("$external", source.ExternalId),
                ("$library", source.ConnectionId + ":" + source.LibraryId)).ConfigureAwait(false);
        }
        await ReportingDb.ExecuteAsync(connection, transaction, """
            INSERT OR REPLACE INTO reporting_tv_history_sources(id,root,connection,external,library)
            SELECT i.id,$root,i.connection,i.external,i.connection||':'||json_extract(s.json,'$.libraryId')
            FROM reporting_items i JOIN documents s ON s.type='SourceItem' AND s.id=i.id WHERE i.title=$root
            """, ct, ("$root", root.Key)).ConfigureAwait(false);
        var metadata = root with
        {
            Sources = [.. root.Sources.Select(source => source with { Files = [] })],
            Leaves = [],
            AssetKeys = [],
            FileReferenceKeys = []
        };
        if (root.Kind == MediaKind.Movie)
        {
            await MovieSourcesAsync(connection, transaction, root, inventory, connections, ct).ConfigureAwait(false);
        }
        await using var counts = ReportingDb.Command(connection, transaction,
            "SELECT count(DISTINCT member),count(*) FROM reporting_tv_sources WHERE root=$root", ("$root", root.Key));
        int episodeCount;
        int copies;
        await using (var reader = await counts.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            await reader.ReadAsync(ct).ConfigureAwait(false);
            episodeCount = root.Kind == MediaKind.Movie ? 0 : reader.GetInt32(0);
            copies = reader.GetInt32(1);
        }
        await AddAsync(connection, transaction, root, metadata, null, root.Kind == MediaKind.Movie ? "movie" : "series", episodeCount,
            copies, true, ct).ConfigureAwait(false);
        var after = "";
        while (true)
        {
            await using var command = ReportingDb.Command(connection, transaction,
                "SELECT id,kind,json,episodes,copies,known FROM reporting_tv_nodes WHERE root=$root AND id>$after ORDER BY id LIMIT 128",
                ("$root", root.Key), ("$after", after));
            var nodes = new List<(CatalogTitle Item, string Kind, int Episodes, int Copies, bool Known)>();
            await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    nodes.Add((JsonSerializer.Deserialize<CatalogTitle>(reader.GetString(2), ModelJson.Options)!, reader.GetString(1), reader.GetInt32(3), reader.GetInt32(4), reader.GetInt32(5) != 0));
                    after = reader.GetString(0);
                }
            }
            if (nodes.Count == 0)
            {
                break;
            }
            foreach (var node in nodes)
            {
                var parent = node.Kind == "season" ? root.Key : node.Item.SeasonNumber is { } season ? CleanupScopes.Key(root.Key, season) : root.Key + "~unmapped~season:-1";
                await AddAsync(connection, transaction, root, node.Item, parent, node.Kind, node.Episodes, node.Copies, node.Known, ct).ConfigureAwait(false);
            }
        }
        await ReportingTvArtworkProjection.RefreshAsync(connection, transaction, root, ct).ConfigureAwait(false);
    }

    private static Task AddAsync(SqliteConnection connection, SqliteTransaction transaction, CatalogTitle root, CatalogTitle item,
        string? parent, string kind, int episodes, int copies, bool known, CancellationToken ct)
    {
        var label = kind == "episode" && item.SeasonNumber is { } season && item.EpisodeNumber is { } episode ?
            "S" + season.ToString("00", CultureInfo.InvariantCulture) + "E" + episode.ToString("00", CultureInfo.InvariantCulture) + " " + item.Title : item.Title;
        var display = parent is null ? item.Title : root.Title + " — " + label;
        var own = TvSearchParser.Normalize(item.Title);
        var words = parent is null ? own : TvSearchParser.Normalize(root.Title) + " " + own;
        return ReportingDb.ExecuteAsync(connection, transaction, """
            INSERT INTO reporting_tv_discovery(id,root,parent,kind,level,season,episode,name,root_name,display,terms,own_terms,compact,json,episodes,copies,known,added,size)
            VALUES($id,$root,$parent,$kind,$level,$season,$episode,$name,$rootName,$display,$terms,$own,$compact,$json,$episodes,$copies,$known,$added,$size)
            """, ct, ("$id", item.Key), ("$root", root.Key), ("$parent", parent), ("$kind", kind), ("$level", parent is null ? 0 : kind == "season" ? 1 : 2),
            ("$season", item.SeasonNumber ?? -1), ("$episode", item.EpisodeNumber ?? -1), ("$name", item.Title.ToUpperInvariant()),
            ("$rootName", root.Title.ToUpperInvariant()), ("$display", display), ("$terms", words), ("$own", own),
            ("$compact", TvSearchParser.Compact(root.Title) + " " + TvSearchParser.Compact(item.Title)), ("$json", JsonSerializer.Serialize(item, ModelJson.Options)),
            ("$episodes", episodes), ("$copies", copies), ("$known", known), ("$added", ReportingDb.Date(item.LatestAddedAt)), ("$size", item.EstimatedBytes));
    }

    private static async Task MovieSourcesAsync(SqliteConnection connection, SqliteTransaction transaction, CatalogTitle root,
        SourceItem[] inventory, Connection[] connections, CancellationToken ct)
    {
        var map = connections.ToDictionary(item => item.Id);
        var identity = new TitleAssetIdentity(root.Key, inventory, map);
        foreach (var source in inventory.Where(source => source.Available && source.Kind == MediaKind.Movie && map.TryGetValue(source.ConnectionId, out var server) && server.Enabled))
        {
            await ReportingDb.ExecuteAsync(connection, transaction, """
                INSERT OR REPLACE INTO reporting_tv_sources(id,root,connection,external,library,season,episode,member,json)
                VALUES($id,$root,$connection,$external,$library,-1,-1,$id,$json)
                """, ct, ("$id", source.Id), ("$root", root.Key), ("$connection", source.ConnectionId), ("$external", source.ExternalId),
                ("$library", source.ConnectionId + ":" + source.LibraryId), ("$json", JsonSerializer.Serialize(source with { Files = [] }, ModelJson.Options))).ConfigureAwait(false);
            for (var index = 0; index < source.Files.Count; index++)
            {
                var file = source.Files[index];
                await ReportingDb.ExecuteAsync(connection, transaction,
                    "INSERT OR REPLACE INTO reporting_tv_files(root,source,file_index,path,asset,size) VALUES($root,$source,$index,$path,$asset,$size)", ct,
                    ("$root", root.Key), ("$source", source.Id), ("$index", index), ("$path", file.Path.Replace('\\', '/')),
                    ("$asset", identity.Key(source, file, out _)), ("$size", file.SizeBytes)).ConfigureAwait(false);
            }
        }
    }

    internal static async Task EnsureAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken ct)
    {
        var connections = await ReportingDb.ReadAsync<Connection>(connection, transaction, "SELECT json FROM documents WHERE type='Connection'", ct).ConfigureAwait(false);
        var after = "";
        while (true)
        {
            var roots = await ReportingDb.ReadAsync<CatalogTitle>(connection, transaction,
                "SELECT json FROM reporting_titles WHERE id>$after ORDER BY id LIMIT 128", ct, ("$after", after)).ConfigureAwait(false);
            if (roots.Length == 0)
            {
                break;
            }
            foreach (var root in roots)
            {
                SourceItem[] sources = [];
                if (root.Kind == MediaKind.Movie)
                {
                    sources = await ReportingDb.ReadAsync<SourceItem>(connection, transaction,
                        "SELECT s.json FROM reporting_items i JOIN documents s ON s.type='SourceItem' AND s.id=i.id WHERE i.title=$root ORDER BY i.id", ct, ("$root", root.Key)).ConfigureAwait(false);
                }
                await RefreshAsync(connection, transaction, root, sources, connections, ct).ConfigureAwait(false);
            }
            after = roots[^1].Key;
        }
        await RefreshFactsAsync(connection, transaction, null, ct).ConfigureAwait(false);
        await ReportingDb.ExecuteAsync(connection, transaction, "UPDATE reporting_tv_discovery_state SET ready=1 WHERE id=1", ct).ConfigureAwait(false);
    }

    internal static async Task RefreshFactsAsync(SqliteConnection connection, SqliteTransaction transaction, string[]? roots, CancellationToken ct)
    {
        using var activity = ReportingActivity.Source.StartActivity("reporting.discovery-facts");
        await ReportingDb.ExecuteAsync(connection, transaction, """
            DELETE FROM reporting_tv_counter_sources WHERE $roots IS NULL OR title IN (SELECT value FROM json_each($roots));
            INSERT OR REPLACE INTO reporting_tv_counter_sources(id,connection,item,title)
            SELECT c.id,c.connection,json_extract(d.json,'$.externalItemId'),c.title FROM reporting_counters c
            JOIN documents d ON d.type='UsageCounter' AND d.id=c.id
            WHERE $roots IS NULL OR c.title IN (SELECT value FROM json_each($roots));
            UPDATE reporting_tv_discovery AS d SET
              recorded=CASE WHEN level=0 THEN coalesce((SELECT sum(t.title_plays)+sum(t.native) FROM reporting_totals t WHERE t.title=d.id),0)
                ELSE coalesce((SELECT n.recorded FROM reporting_tv_nodes n WHERE n.id=d.id),0) END,
              last=CASE WHEN level=0 THEN max(coalesce((SELECT max(h.last) FROM reporting_history h WHERE h.title=d.id),-1e100),
                coalesce((SELECT max(c.last) FROM reporting_counters c WHERE c.title=d.id),-1e100))
                ELSE coalesce((SELECT n.last FROM reporting_tv_nodes n WHERE n.id=d.id),-1e100) END,
              provider=CASE WHEN level=0 THEN (SELECT sum(c.plays) FROM reporting_counters c WHERE c.title=d.id)
                ELSE (SELECT sum(s.provider) FROM reporting_tv_members m JOIN reporting_tv_sources s ON s.id=m.source WHERE m.node=d.id) END,
              resume=CASE WHEN level=0 THEN coalesce((SELECT max(c.resume) FROM reporting_counters c WHERE c.title=d.id),0)
                ELSE coalesce((SELECT max(s.resume) FROM reporting_tv_members m JOIN reporting_tv_sources s ON s.id=m.source WHERE m.node=d.id),0) END
            WHERE $roots IS NULL OR root IN (SELECT value FROM json_each($roots));
            """, ct, ("$roots", roots is null ? null : JsonSerializer.Serialize(roots))).ConfigureAwait(false);
    }
}
