using System.Text.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

internal static class PreparedCleanupPage
{
    internal const string PageCte = "WITH selected AS MATERIALIZED (SELECT * FROM " + PreparedCleanupReadiness.Table + """
             WHERE id IN (SELECT value FROM json_each($keys)) AND inventory_flags=0),
             members AS (
               SELECT n.root,s.id FROM selected n CROSS JOIN reporting_tv_members m CROSS JOIN reporting_tv_sources s
               WHERE m.node=n.id AND s.id=m.source AND ($libraries='[]' OR s.library IN (SELECT value FROM json_each($libraries)))
               UNION
               SELECT n.root,s.id FROM selected n CROSS JOIN reporting_tv_sources s
               WHERE n.level=0 AND s.root=n.root AND ($libraries='[]' OR s.library IN (SELECT value FROM json_each($libraries)))
             )
            """;

    internal const string FlagsSql = """
             SELECT n.id,n.inventory_flags,n.inventory_copies,n.safety_flags=0 AND n.own_flags=0 AND (n.root_flags & ~$unknown)=0 AND (n.parent_flags & ~$unknown)=0
             FROM temp.prepared_cleanup_rows n
             WHERE n.id IN (SELECT value FROM json_each($keys)) OR n.kind='episode' AND EXISTS(
               SELECT 1 FROM selected parent
               WHERE parent.root=n.root AND (parent.level=0 OR parent.kind='season' AND parent.season=n.season))
            """;

    internal static async Task<Dictionary<string, TvHierarchyNode>> ReadAsync(SqliteConnection connection, SqliteTransaction transaction,
        TvScopeRow[] rows, Dictionary<string, TitleMetrics> metrics, Dictionary<string, TitleMetrics> rootMetrics,
        Dictionary<string, CleanupEligibility> eligibility, CleanupPolicy policy, CancellationToken ct)
    {
        var result = new Dictionary<string, TvHierarchyNode>();
        if (rows.Length == 0)
        {
            return result;
        }
        // Preparation already vetoed every ownership conflict in this transaction. Only blocked
        // rows can need an owner name or an explanation that the index is still being built.
        var blocked = rows.Where(row => eligibility[row.Key].BlockingReasons.Length != 0).Select(row => row.Key).ToArray();
        var ownership = await ReportingCleanupOwnership.ReadAsync(connection, transaction, blocked, ct, policy.LibraryIds).ConfigureAwait(false);
        var rootsJson = JsonSerializer.Serialize(rows.Select(row => row.Root).Distinct());
        var keysJson = JsonSerializer.Serialize(rows.Select(row => row.Key));
        var librariesJson = JsonSerializer.Serialize(policy.LibraryIds);
        SqliteCommand Command(string sql) => ReportingDb.Command(connection, transaction, PageCte + sql,
            ("$keys", keysJson), ("$libraries", librariesJson), ("$unknown", ReportingTvPolicy.UnknownMask));
        var flags = new Dictionary<string, (long Flags, long Copies, bool Eligible)>();
        await using (var command = Command(FlagsSql))
        {
            using var activity = ReportingActivity.Source.StartActivity("reporting.tv-discovery.proof.flags");
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                flags.Add(reader.GetString(0), (reader.GetInt64(1), reader.GetInt64(2), reader.GetBoolean(3)));
            }
        }
        var sources = new Dictionary<string, List<SourceItem>>();
        await using (var command = Command("""
             SELECT i.root,i.json FROM members m CROSS JOIN reporting_cleanup_inventory_sources i WHERE i.root=m.root AND i.id=m.id
             UNION
             SELECT p.root,p.json FROM selected n CROSS JOIN reporting_cleanup_inventory_sources p
             WHERE p.root=n.root AND p.kind IN ('series','movie') AND ($libraries='[]' OR p.library IN (SELECT value FROM json_each($libraries)))
            """))
        {
            using var activity = ReportingActivity.Source.StartActivity("reporting.tv-discovery.proof.sources");
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var root = reader.GetString(0);
                if (!sources.TryGetValue(root, out var members))
                {
                    members = [];
                    sources.Add(root, members);
                }
                members.Add(JsonSerializer.Deserialize<SourceItem>(reader.GetString(1), ModelJson.Options)!);
            }
        }
        var connections = await ReportingDb.ReadAsync<Connection>(connection, transaction,
            "SELECT json FROM reporting_cleanup_connections WHERE id IN (SELECT value FROM json_each($connections)) ORDER BY id", ct,
            ("$connections", JsonSerializer.Serialize(sources.Values.SelectMany(items => items).Select(item => item.ConnectionId).Distinct()))).ConfigureAwait(false);
        var resolved = new List<(string Source, string Path, string Key, bool Verified)>();
        await using (var command = ReportingDb.Command(connection, transaction, """
            SELECT source,path,asset,mapped FROM reporting_cleanup_inventory_files
            WHERE root IN (SELECT value FROM json_each($roots)) AND source IN (SELECT value FROM json_each($sources))
            """, ("$roots", rootsJson), ("$sources", JsonSerializer.Serialize(sources.Values.SelectMany(items => items).Select(item => item.Id).Distinct()))))
        {
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                resolved.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetBoolean(3)));
            }
        }
        var identity = new TitleAssetIdentity(resolved.DistinctBy(file => (file.Source, file.Path)));
        using var buildActivity = ReportingActivity.Source.StartActivity("reporting.tv-discovery.proof.build");
        foreach (var row in rows)
        {
            var ready = flags[row.Key];
            var reasons = ReportingCleanupReadiness.Reasons(ready.Flags).ToList();
            reasons.AddRange(eligibility[row.Key].BlockingReasons);
            reasons.AddRange(eligibility[row.Key].OwnReasons.Concat(eligibility[row.Key].AncestorReasons
                .Where(issue => CleanupPolicyRules.Eligible(issue.Code) == false)).Select(issue => issue.Message));
            CatalogTitle? scope = null;
            var children = new Dictionary<string, CatalogTitle>();
            if (ready.Flags == 0 && sources.TryGetValue(row.Root, out var inventory))
            {
                var parents = inventory.Where(item => item.Kind is MediaKind.Movie or MediaKind.Series).ToArray();
                var leaves = inventory.Where(item => item.Kind is MediaKind.Movie or MediaKind.Episode).ToArray();
                var root = rootMetrics[row.Root].Item with { Sources = parents, Leaves = leaves };
                var members = leaves.Where(item => row.Key == row.Root || item.SeasonNumber == row.Item.SeasonNumber &&
                    (row.Kind != "episode" || item.EpisodeNumber == row.Item.EpisodeNumber)).ToArray();
                scope = CleanupScopes.Build(root, parents, members, connections, row.Item.ScopeKind,
                    row.Item.SeasonNumber, row.Item.EpisodeNumber, identity);
                reasons.AddRange(scope.ScopeReasons);
                if (!scope.SharedAssetsVerified)
                {
                    reasons.Add("Prepared file ownership could not be verified. Refresh this scope.");
                }
                foreach (var group in members.Where(item => item.Kind == MediaKind.Episode && item.SeasonNumber is >= 0 && item.EpisodeNumber is > 0)
                    .GroupBy(item => (item.SeasonNumber, item.EpisodeNumber)))
                {
                    var key = CleanupScopes.Key(row.Root, group.Key.SeasonNumber!.Value, group.Key.EpisodeNumber);
                    if (flags.TryGetValue(key, out var child) && child.Flags == 0 && child.Eligible)
                    {
                        var candidate = CleanupScopes.Build(root, parents, group.ToArray(), connections, CleanupScopeKind.Episode,
                            group.Key.SeasonNumber, group.Key.EpisodeNumber, identity);
                        if (candidate.ScopeReasons.Length == 0 && candidate.SharedAssetsVerified)
                        {
                            children.Add(key, candidate);
                        }
                    }
                }
            }
            // Finite scopes may only be narrowed using a fingerprint for every exact child.
            var complete = scope is not null && reasons.Count == 0 && ready.Eligible &&
                (scope.ScopeKind == CleanupScopeKind.WholeTitle || children.Count == scope.EpisodeCount);
            result.Add(row.Key, new TvHierarchyNode
            {
                Key = row.Key,
                SeasonNumber = row.Item.SeasonNumber,
                EpisodeNumber = row.Item.EpisodeNumber,
                EpisodeCount = scope?.EpisodeCount ?? row.EpisodeCount,
                Complete = complete,
                SourceItemIds = scope?.Sources.Select(item => item.Id).ToArray() ?? [],
                EpisodeKeys = scope?.Leaves.Where(item => item.Kind == MediaKind.Episode && item.SeasonNumber is >= 0 && item.EpisodeNumber is > 0)
                    .Select(item => CleanupScopes.Key(row.Root, item.SeasonNumber!.Value, item.EpisodeNumber)).Distinct().Order().ToArray() ?? [],
                AssetKeys = scope?.AssetKeys ?? [],
                EpisodeFingerprints = children.ToDictionary(item => item.Key, item => item.Value.Fingerprint),
                EpisodeAssets = children.ToDictionary(item => item.Key, item => item.Value.AssetKeys),
                SourceLabels = connections.ToDictionary(item => item.Id, item => item.Name),
                Candidate = new(metrics[row.Key] with { Item = scope ?? row.Item }, complete, [.. reasons.Distinct()])
                {
                    Eligibility = eligibility[row.Key],
                    ActivePlan = ownership.GetValueOrDefault(row.Key)
                }
            });
        }
        return result;
    }
}
