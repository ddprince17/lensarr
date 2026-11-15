using System.Text.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>Current file ownership facts, maintained only when cleanup-relevant inventory changes.</summary>
internal static class ReportingCleanupInventory
{
    internal const string Schema = """
        CREATE TABLE IF NOT EXISTS reporting_cleanup_inventory_ready(id INTEGER PRIMARY KEY CHECK(id=1),ready INTEGER NOT NULL);
        INSERT OR IGNORE INTO reporting_cleanup_inventory_ready(id,ready) VALUES(1,0);
        CREATE TABLE IF NOT EXISTS reporting_cleanup_connections(
          id TEXT PRIMARY KEY,enabled INTEGER NOT NULL,deletion INTEGER NOT NULL,error INTEGER NOT NULL,
          synced REAL,identity TEXT,json TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS reporting_cleanup_settings(id INTEGER PRIMARY KEY CHECK(id=1),minutes INTEGER NOT NULL);
        INSERT OR IGNORE INTO reporting_cleanup_settings(id,minutes)
          VALUES(1,coalesce((SELECT json_extract(json,'$.syncMinutes') FROM documents WHERE type='AppSettings' LIMIT 1),60));
        CREATE TRIGGER IF NOT EXISTS reporting_cleanup_settings_insert AFTER INSERT ON documents WHEN new.type='AppSettings' BEGIN
          UPDATE reporting_cleanup_settings SET minutes=coalesce(json_extract(new.json,'$.syncMinutes'),60) WHERE id=1;
        END;
        CREATE TRIGGER IF NOT EXISTS reporting_cleanup_settings_update AFTER UPDATE ON documents WHEN new.type='AppSettings' BEGIN
          UPDATE reporting_cleanup_settings SET minutes=coalesce(json_extract(new.json,'$.syncMinutes'),60) WHERE id=1;
        END;
        CREATE TRIGGER IF NOT EXISTS reporting_cleanup_settings_delete AFTER DELETE ON documents WHEN old.type='AppSettings' BEGIN
          UPDATE reporting_cleanup_settings SET minutes=60 WHERE id=1;
        END;
        CREATE TABLE IF NOT EXISTS reporting_cleanup_inventory_state(root TEXT PRIMARY KEY,fingerprint TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS reporting_cleanup_inventory_sources(
          id TEXT NOT NULL,root TEXT NOT NULL,connection TEXT NOT NULL,external TEXT NOT NULL,
          parent TEXT,library TEXT NOT NULL,kind TEXT NOT NULL,season INTEGER,episode INTEGER,
          verified INTEGER NOT NULL,files INTEGER NOT NULL,json TEXT NOT NULL,PRIMARY KEY(root,id));
        CREATE INDEX IF NOT EXISTS reporting_cleanup_inventory_root ON reporting_cleanup_inventory_sources(root,kind,season,episode,library,id);
        CREATE TABLE IF NOT EXISTS reporting_cleanup_inventory_files(
          source TEXT NOT NULL,root TEXT NOT NULL,path TEXT NOT NULL,asset TEXT NOT NULL,
          reference TEXT NOT NULL,mapped INTEGER NOT NULL,size INTEGER,PRIMARY KEY(root,source,path));
        CREATE INDEX IF NOT EXISTS reporting_cleanup_inventory_asset ON reporting_cleanup_inventory_files(root,asset,source);
        CREATE INDEX IF NOT EXISTS reporting_cleanup_inventory_reference ON reporting_cleanup_inventory_files(reference,root,source);
        """;

    internal static async Task EnsureAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken ct)
    {
        await ReportingCleanupSafety.RebuildAsync(connection, transaction, ct).ConfigureAwait(false);
        var connections = await ReportingDb.ReadAsync<Connection>(connection, transaction,
            "SELECT json FROM documents WHERE type='Connection'", ct).ConfigureAwait(false);
        var after = "";
        while (true)
        {
            var roots = await ReportingDb.ReadAsync<CatalogTitle>(connection, transaction, """
                SELECT json FROM reporting_titles WHERE id>$after
                  AND id NOT IN (SELECT root FROM reporting_cleanup_inventory_state) ORDER BY id LIMIT 128
                """, ct, ("$after", after)).ConfigureAwait(false);
            if (roots.Length == 0)
            {
                break;
            }
            foreach (var root in roots)
            {
                var sources = await ReportingDb.ReadAsync<SourceItem>(connection, transaction, """
                    SELECT s.json FROM reporting_items i JOIN documents s ON s.type='SourceItem' AND s.id=i.id
                    WHERE i.title=$root ORDER BY i.id
                    """, ct, ("$root", root.Key)).ConfigureAwait(false);
                var identity = new ContentIdentity
                {
                    Id = root.Key,
                    Kind = root.Kind,
                    Aliases = root.Aliases,
                    SourceItemIds = root.Sources.Select(source => source.Id).ToArray()
                };
                var current = CatalogService.BuildCatalog(connections, sources, [identity]).Titles.SingleOrDefault();
                if (current is not null)
                {
                    await RefreshAsync(connection, transaction, current, connections, ct).ConfigureAwait(false);
                }
            }
            after = roots[^1].Key;
        }
        await ReportingDb.ExecuteAsync(connection, transaction,
            "UPDATE reporting_cleanup_inventory_ready SET ready=1 WHERE id=1", ct).ConfigureAwait(false);
    }

    internal static async Task RefreshAsync(SqliteConnection connection, SqliteTransaction transaction, CatalogTitle root,
        Connection[] connections, CancellationToken ct)
    {
        using var activity = ReportingActivity.Source.StartActivity("reporting.cleanup-inventory");
        var map = connections.ToDictionary(item => item.Id);
        var sources = root.Sources.Concat(root.Leaves).DistinctBy(item => item.Id).Select(Normalize).OrderBy(item => item.Id).ToArray();
        var fingerprint = CleanupActions.Hash(new
        {
            root.Key,
            Sources = sources,
            Connections = connections.Where(item => sources.Any(source => source.ConnectionId == item.Id)).OrderBy(item => item.Id).Select(item => new
            {
                item.Id,
                item.Enabled,
                item.BaseUrl,
                item.ServerIdentity,
                item.Kind,
                item.LibraryIds,
                item.StorageRoots,
                item.SharedMediaGroupId
            })
        });
        await using var current = ReportingDb.Command(connection, transaction,
            "SELECT fingerprint FROM reporting_cleanup_inventory_state WHERE root=$root", ("$root", root.Key));
        if (Equals(await current.ExecuteScalarAsync(ct).ConfigureAwait(false), fingerprint))
        {
            return;
        }
        await RemoveAsync(connection, transaction, root.Key, ct).ConfigureAwait(false);
        var leaves = root.Leaves.Select(item => item.Id).ToHashSet();
        var identity = new TitleAssetIdentity(root.Key, root.Leaves, map);
        foreach (var source in sources)
        {
            await ReportingDb.ExecuteAsync(connection, transaction, """
                INSERT INTO reporting_cleanup_inventory_sources(id,root,connection,external,parent,library,kind,season,episode,verified,files,json)
                VALUES($id,$root,$connection,$external,$parent,$library,$kind,$season,$episode,$verified,$files,$json)
                """, ct, ("$id", source.Id), ("$root", root.Key), ("$connection", source.ConnectionId), ("$external", source.ExternalId),
                ("$parent", source.SeriesExternalId), ("$library", source.ConnectionId + ":" + source.LibraryId),
                ("$kind", source.Kind.ToString().ToLowerInvariant()), ("$season", source.SeasonNumber), ("$episode", source.EpisodeNumber),
                ("$verified", source.ItemDeletionVerified && source.SeasonNumber is >= 0 && source.EpisodeNumber is > 0 &&
                    (source.EpisodeEndNumber is null || source.EpisodeEndNumber == source.EpisodeNumber)),
                ("$files", source.Files.Count), ("$json", JsonSerializer.Serialize(source, ModelJson.Options))).ConfigureAwait(false);
            if (!leaves.Contains(source.Id))
            {
                continue;
            }
            foreach (var file in source.Files.DistinctBy(item => item.Path))
            {
                var asset = identity.Key(source, file, out var mapped);
                await ReportingDb.ExecuteAsync(connection, transaction, """
                    INSERT INTO reporting_cleanup_inventory_files(source,root,path,asset,reference,mapped,size)
                    VALUES($source,$root,$path,$asset,$reference,$mapped,$size)
                    """, ct, ("$source", source.Id), ("$root", root.Key), ("$path", file.Path), ("$asset", asset),
                    ("$reference", AssetIdentity.Key(map[source.ConnectionId], file, out _)), ("$mapped", mapped),
                    ("$size", file.SizeBytes)).ConfigureAwait(false);
            }
        }
        await ReportingDb.ExecuteAsync(connection, transaction,
            "INSERT INTO reporting_cleanup_inventory_state(root,fingerprint) VALUES($root,$fingerprint)", ct,
            ("$root", root.Key), ("$fingerprint", fingerprint)).ConfigureAwait(false);
    }

    internal static Task RemoveAsync(SqliteConnection connection, SqliteTransaction transaction, string root, CancellationToken ct) =>
        ReportingDb.ExecuteAsync(connection, transaction, """
            DELETE FROM reporting_cleanup_inventory_files WHERE root=$root;
            DELETE FROM reporting_cleanup_inventory_sources WHERE root=$root;
            DELETE FROM reporting_cleanup_inventory_state WHERE root=$root;
            """, ct, ("$root", root));

    private static SourceItem Normalize(SourceItem source) => source with
    {
        LastObservedAt = default,
        Poster = null,
        SeasonPoster = null,
        PosterImage = null
    };
}
