using System.Text.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

internal sealed class ReportingProjection(SqliteConnection connection, SqliteTransaction transaction)
{
    private const int BatchSize = 128;
    internal ReportingProjectionMetrics Metrics { get; } = new();

    internal async Task RebuildAsync(CancellationToken ct)
    {
        await ReportingDb.ExecuteAsync(connection, transaction, "UPDATE reporting_tv_state SET ready=0 WHERE id=1", ct).ConfigureAwait(false);
        await ReportingDb.ExecuteAsync(connection, transaction, """
            DELETE FROM reporting_titles; DELETE FROM reporting_posters; DELETE FROM reporting_assets; DELETE FROM reporting_protections;
            DELETE FROM reporting_events; DELETE FROM reporting_daily; DELETE FROM reporting_totals; DELETE FROM reporting_history; DELETE FROM reporting_history_people;
            DELETE FROM reporting_counters; DELETE FROM reporting_people; DELETE FROM reporting_uncertain;
            """, ct).ConfigureAwait(false);
        await ReportingCleanupSafety.RebuildAsync(connection, transaction, ct).ConfigureAwait(false);
        await RebuildItemsAsync(ct).ConfigureAwait(false);
        await RebuildAccountsAsync(ct).ConfigureAwait(false);
        await ForKeysAsync("SELECT id FROM documents WHERE type='ContentIdentity' AND id>$after ORDER BY id LIMIT 128",
            key => RefreshTitleAsync(key, ct), ct).ConfigureAwait(false);
        await RefreshAllEventsAsync(ct).ConfigureAwait(false);
        await RefreshUsageAsync(ct).ConfigureAwait(false);
        await RefreshPeopleAsync(ct).ConfigureAwait(false);
        await ForKeysAsync("SELECT id FROM documents WHERE type='CleanupBatch' AND id>$after ORDER BY id LIMIT 128", key => RefreshBatchAsync(key, ct), ct).ConfigureAwait(false);
        await ReportingDb.ExecuteAsync(connection, transaction,
            "INSERT OR REPLACE INTO reporting_state(id,version) VALUES(1,1)", ct).ConfigureAwait(false);
    }

    internal async Task ApplyAsync(ReportingChanges changes, CancellationToken ct)
    {
        await ReportingCleanupSafety.ApplyAsync(connection, transaction, changes, ct).ConfigureAwait(false);
        foreach (var batch in changes.BatchIds)
        {
            await RefreshBatchAsync(batch, ct).ConfigureAwait(false);
        }

        if (changes.Accounts)
        {
            if (!changes.AllEvents)
            {
                await ReportingDb.ExecuteAsync(connection, transaction, """
                    CREATE TEMP TABLE IF NOT EXISTS reporting_previous_accounts(
                      connection TEXT NOT NULL,external TEXT NOT NULL,person TEXT NOT NULL,PRIMARY KEY(connection,external));
                    DELETE FROM reporting_previous_accounts;
                    INSERT INTO reporting_previous_accounts SELECT connection,external,person FROM reporting_accounts;
                    """, ct).ConfigureAwait(false);
            }
            await RebuildAccountsAsync(ct).ConfigureAwait(false);
            if (!changes.AllEvents)
            {
                await AddAccountPartitionsAsync(changes.Partitions, ct).ConfigureAwait(false);
            }
        }

        foreach (var source in changes.SourceIds)
        {
            foreach (var title in await ReportingDb.KeysAsync(connection, transaction,
                "SELECT title FROM reporting_items WHERE id=$id UNION SELECT title FROM reporting_membership WHERE source=$id", ct, ("$id", source)).ConfigureAwait(false))
            {
                changes.TitleIds.Add(title);
            }
        }
        if (changes.Items)
        {
            await RebuildItemsAsync(ct).ConfigureAwait(false);
        }

        foreach (var source in changes.SourceIds)
        {
            foreach (var title in await ReportingDb.KeysAsync(connection, transaction,
                "SELECT title FROM reporting_items WHERE id=$id UNION SELECT title FROM reporting_membership WHERE source=$id", ct, ("$id", source)).ConfigureAwait(false))
            {
                changes.TitleIds.Add(title);
            }
        }
        if (changes.AllTitles)
        {
            await ForKeysAsync("SELECT id FROM documents WHERE type='ContentIdentity' AND id>$after ORDER BY id LIMIT 128",
                key => RefreshTitleAsync(key, ct), ct).ConfigureAwait(false);
        }
        else
        {
            foreach (var key in changes.TitleIds)
            {
                await RefreshTitleAsync(key, ct).ConfigureAwait(false);
            }
        }
        foreach (var rule in changes.RuleIds)
        {
            await RefreshRuleAsync(rule, ct).ConfigureAwait(false);
        }

        if (changes.Usage || changes.CounterIds.Count > BatchSize)
        {
            await RefreshUsageAsync(ct).ConfigureAwait(false);
        }
        else
        {
            foreach (var id in changes.CounterIds)
            {
                await RefreshUsageAsync(ct, id).ConfigureAwait(false);
            }
        }

        if (changes.People)
        {
            await RefreshPeopleAsync(ct).ConfigureAwait(false);
        }
        else
        {
            var people = new HashSet<string>(changes.PersonIds);
            foreach (var (accountConnection, user) in changes.EvidenceUsers)
            {
                foreach (var person in await ReportingDb.KeysAsync(connection, transaction,
                    "SELECT person FROM reporting_accounts WHERE connection=$connection AND external=$user", ct,
                    ("$connection", accountConnection), ("$user", user)).ConfigureAwait(false))
                {
                    people.Add(person);
                }
            }

            foreach (var person in people)
            {
                await RefreshPersonAsync(person, ct).ConfigureAwait(false);
            }
        }
        await ReportingHistoryInvalidation.ExpandAsync(connection, transaction, changes, ct).ConfigureAwait(false);
        if (changes.AllEvents)
        {
            await RefreshAllEventsAsync(ct).ConfigureAwait(false);
        }
        else
        {
            foreach (var partition in changes.Partitions)
            {
                await RefreshPartitionAsync(partition.Server, partition.Item, ct, changes.ForcePartitions.Contains(partition)).ConfigureAwait(false);
            }
        }
        if (changes.TvChanged)
        {
            string[]? roots = null;
            // Account remapping changes viewer attribution, not title-wide usage totals.
            // Changed evidence partitions already identify every root whose precedence can change.
            if (!changes.AllTitles && !changes.AllEvents)
            {
                var selected = changes.TitleIds.ToHashSet();
                foreach (var partition in changes.Partitions.Concat(changes.TvItems))
                {
                    selected.UnionWith(await ReportingDb.KeysAsync(connection, transaction,
                        "SELECT title FROM reporting_items WHERE connection=$connection AND external=$external UNION SELECT title FROM reporting_membership WHERE source=$source", ct,
                        ("$connection", partition.Server), ("$external", partition.Item), ("$source", Identity.For(partition.Server, partition.Item))).ConfigureAwait(false));
                }
                selected.UnionWith(await ReportingDb.KeysAsync(connection, transaction,
                    "SELECT DISTINCT c.title FROM reporting_counters c WHERE c.id IN (SELECT value FROM json_each($ids)) AND c.title IS NOT NULL", ct,
                    ("$ids", JsonSerializer.Serialize(changes.CounterIds))).ConfigureAwait(false));
                roots = selected.ToArray();
            }
            if (roots is null || roots.Length > 0)
            {
                await ReportingTvCatalog.RefreshFactsAsync(connection, transaction, roots, ct).ConfigureAwait(false);
            }
            await ReportingTvCatalog.AdvanceAsync(connection, transaction, ct).ConfigureAwait(false);
        }
    }

    private async Task AddAccountPartitionsAsync(HashSet<(string Server, string Item)> partitions, CancellationToken ct)
    {
        using var activity = ReportingActivity.Source.StartActivity("reporting.account-partitions");
        await using var command = ReportingDb.Command(connection, transaction, """
            WITH changed AS (
              SELECT p.connection,p.external FROM reporting_previous_accounts p
              LEFT JOIN reporting_accounts a ON a.connection=p.connection AND a.external=p.external WHERE a.person IS NOT p.person
              UNION
              SELECT a.connection,a.external FROM reporting_accounts a
              LEFT JOIN reporting_previous_accounts p ON p.connection=a.connection AND p.external=a.external WHERE p.person IS NOT a.person
            )
            SELECT DISTINCT json_extract(e.json,'$.mediaServerConnectionId'),json_extract(e.json,'$.externalItemId')
            FROM changed a JOIN documents e ON e.type='PlayEvent' AND json_extract(e.json,'$.connectionId')=a.connection
              AND json_extract(e.json,'$.externalUserId')=a.external
            """);
        await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                partitions.Add((reader.GetString(0), reader.GetString(1)));
            }
        }
        await ReportingDb.ExecuteAsync(connection, transaction, "DROP TABLE reporting_previous_accounts", ct).ConfigureAwait(false);
    }

    private Task RebuildItemsAsync(CancellationToken ct) => ReportingDb.ExecuteAsync(connection, transaction, """
        DELETE FROM reporting_membership;
        INSERT OR REPLACE INTO reporting_membership SELECT ids.value,i.id FROM documents i,json_each(i.json,'$.sourceItemIds') ids WHERE i.type='ContentIdentity';
        DELETE FROM reporting_items;
        INSERT OR REPLACE INTO reporting_items(id,connection,external,title)
        SELECT s.id,json_extract(s.json,'$.connectionId'),json_extract(s.json,'$.externalId'),i.id
        FROM documents i,json_each(i.json,'$.sourceItemIds') ids JOIN documents s ON s.type='SourceItem' AND s.id=ids.value
        WHERE i.type='ContentIdentity';
        INSERT OR REPLACE INTO reporting_items(id,connection,external,title)
        SELECT e.id,json_extract(e.json,'$.connectionId'),json_extract(e.json,'$.externalId'),r.title
        FROM documents e JOIN reporting_items r ON r.connection=json_extract(e.json,'$.connectionId')
          AND r.external=json_extract(e.json,'$.seriesExternalId')
        WHERE e.type='SourceItem' AND json_extract(e.json,'$.kind')='episode';
        """, ct);

    private async Task RebuildAccountsAsync(CancellationToken ct)
    {
        using var activity = ReportingActivity.Source.StartActivity("reporting.accounts");
        await ReportingDb.ExecuteAsync(connection, transaction, """
        DELETE FROM reporting_accounts;
        INSERT INTO reporting_accounts(connection,external,person,account)
        WITH RECURSIVE ancestry(origin,id,path,depth) AS (
          SELECT id,id,'|'||id||'|',0 FROM documents WHERE type='Person'
          UNION ALL
          SELECT a.origin,json_extract(p.json,'$.mergedIntoId'),a.path||json_extract(p.json,'$.mergedIntoId')||'|',a.depth+1
          FROM ancestry a JOIN documents p ON p.type='Person' AND p.id=a.id
          WHERE json_extract(p.json,'$.mergedIntoId') IS NOT NULL AND a.depth<1000
            AND instr(a.path,'|'||json_extract(p.json,'$.mergedIntoId')||'|')=0
        ), canonical AS (
          SELECT origin,id,row_number() OVER(PARTITION BY origin ORDER BY depth DESC) rank FROM ancestry
        ), eligible AS (
          SELECT u.* FROM documents u WHERE u.type='ExternalUser' AND coalesce(json_extract(u.json,'$.isSystemIdentity'),0)=0
            AND NOT EXISTS(SELECT 1 FROM documents provider WHERE provider.type='Connection'
              AND provider.id=json_extract(u.json,'$.connectionId') AND json_extract(provider.json,'$.kind')='tautulli'
              AND json_extract(u.json,'$.externalId')='0')
        ), aliases AS (
          SELECT json_extract(u.json,'$.connectionId') connection,json_extract(u.json,'$.externalId') external,
            coalesce(c.id,json_extract(u.json,'$.personId')) person,u.id account,0 priority
          FROM eligible u LEFT JOIN canonical c ON c.origin=json_extract(u.json,'$.personId') AND c.rank=1 WHERE u.type='ExternalUser'
          UNION ALL
          SELECT json_extract(u.json,'$.connectionId'),json_extract(u.json,'$.providerAccountId'),
            coalesce(c.id,json_extract(u.json,'$.personId')),u.id,1
          FROM eligible u LEFT JOIN canonical c ON c.origin=json_extract(u.json,'$.personId') AND c.rank=1
          WHERE u.type='ExternalUser' AND json_extract(u.json,'$.providerAccountId') IS NOT NULL
            AND json_extract(u.json,'$.providerAccountId')<>json_extract(u.json,'$.externalId')
        ) SELECT connection,external,person,account FROM (
          SELECT *,row_number() OVER(PARTITION BY connection,external ORDER BY priority DESC,account DESC) rank FROM aliases
        ) WHERE rank=1;
        """, ct).ConfigureAwait(false);
        await RebuildPersonMatchesAsync(ct).ConfigureAwait(false);
    }

    internal Task RebuildPersonMatchesAsync(CancellationToken ct) => ReportingDb.ExecuteAsync(connection, transaction, """
        DELETE FROM reporting_person_emails;
        INSERT OR IGNORE INTO reporting_person_emails(email,person)
        SELECT reporting_email(json_extract(json,'$.email')),id FROM documents
        WHERE type='Person' AND json_extract(json,'$.mergedIntoId') IS NULL AND coalesce(json_extract(json,'$.isSystemIdentity'),0)=0 AND reporting_email(json_extract(json,'$.email')) IS NOT NULL;
        INSERT OR IGNORE INTO reporting_person_emails(email,person)
        SELECT reporting_email(json_extract(u.json,'$.email')),a.person FROM reporting_accounts a
        JOIN documents u ON u.type='ExternalUser' AND u.id=a.account
        JOIN documents p ON p.type='Person' AND p.id=a.person
        WHERE json_extract(p.json,'$.mergedIntoId') IS NULL AND coalesce(json_extract(p.json,'$.isSystemIdentity'),0)=0 AND reporting_email(json_extract(u.json,'$.email')) IS NOT NULL;
        DELETE FROM reporting_person_names;
        INSERT OR IGNORE INTO reporting_person_names(normalized,name,person)
        SELECT reporting_username(json_extract(p.json,'$.name')),json_extract(p.json,'$.name'),p.id FROM documents p
        WHERE p.type='Person' AND json_extract(p.json,'$.mergedIntoId') IS NULL AND coalesce(json_extract(p.json,'$.isSystemIdentity'),0)=0 AND reporting_username(json_extract(p.json,'$.name')) IS NOT NULL
          AND NOT EXISTS(SELECT 1 FROM reporting_accounts a JOIN documents u ON u.type='ExternalUser' AND u.id=a.account
            WHERE a.person=p.id AND reporting_placeholder_name(json_extract(p.json,'$.name'),json_extract(u.json,'$.externalId')));
        INSERT OR IGNORE INTO reporting_person_names(normalized,name,person)
        SELECT reporting_username(json_extract(u.json,'$.name')),json_extract(u.json,'$.name'),a.person FROM reporting_accounts a
        JOIN documents u ON u.type='ExternalUser' AND u.id=a.account
        JOIN documents p ON p.type='Person' AND p.id=a.person
        WHERE json_extract(p.json,'$.mergedIntoId') IS NULL AND coalesce(json_extract(p.json,'$.isSystemIdentity'),0)=0 AND json_extract(u.json,'$.identityResolved')=1
          AND NOT reporting_placeholder_name(json_extract(u.json,'$.name'),json_extract(u.json,'$.externalId'))
          AND reporting_username(json_extract(u.json,'$.name')) IS NOT NULL;
        """, ct);

    private async Task RefreshTitleAsync(string key, CancellationToken ct)
    {
        Metrics.Titles++;
        await ReportingDb.ExecuteAsync(connection, transaction, """
            DELETE FROM reporting_titles WHERE id=$id;
            DELETE FROM reporting_posters WHERE title=$id;
            DELETE FROM reporting_assets WHERE title=$id;
            DELETE FROM reporting_protections WHERE title=$id;
            """, ct, ("$id", key)).ConfigureAwait(false);
        await ReportingTvCatalog.RemoveAsync(connection, transaction, key, ct).ConfigureAwait(false);
        var identities = await ReportingDb.ReadAsync<ContentIdentity>(connection, transaction,
            "SELECT json FROM documents WHERE type='ContentIdentity' AND id=$id", ct, ("$id", key)).ConfigureAwait(false);
        if (identities.Length == 0)
        {
            await ReportingCleanupInventory.RemoveAsync(connection, transaction, key, ct).ConfigureAwait(false);
            return;
        }

        var connections = await ConnectionsAsync(ct).ConfigureAwait(false);
        var sources = await ReportingDb.ReadAsync<SourceItem>(connection, transaction, """
            SELECT s.json FROM reporting_items r JOIN documents s ON s.type='SourceItem' AND s.id=r.id
            WHERE r.title=$id ORDER BY s.id
            """, ct, ("$id", key)).ConfigureAwait(false);
        var item = CatalogService.BuildCatalog(connections, sources, identities).Titles.SingleOrDefault();
        if (item is null)
        {
            await ReportingCleanupInventory.RemoveAsync(connection, transaction, key, ct).ConfigureAwait(false);
            return;
        }

        await ReportingTvCatalog.RefreshAsync(connection, transaction, item, sources, connections, ct).ConfigureAwait(false);
        var connectionMap = connections.ToDictionary(c => c.Id);
        var sets = TitleAssetIdentity.SourceSets(item, connectionMap).Values.ToArray();
        var overlaps = sets.Any(a => sets.Any(b => a.Overlaps(b) && !a.SetEquals(b)));
        var metadata = item with
        {
            Sources = [.. item.Sources.Select(source => source with { Files = [] })],
            Leaves = [],
            AssetKeys = [],
            FileReferenceKeys = []
        };
        await ReportingDb.ExecuteAsync(connection, transaction, """
            INSERT INTO reporting_titles(id,json,name,search,kind,year,added,size,partial_overlap)
            VALUES($id,$json,$name,$search,$kind,$year,$added,$size,$overlap)
            """, ct, ("$id", key), ("$json", JsonSerializer.Serialize(metadata, ModelJson.Options)),
            ("$name", item.Title.ToUpperInvariant()), ("$search", $"{item.Title} {item.Year} {(item.Kind == MediaKind.Series ? "TV series show" : "movie film")}".ToUpperInvariant()),
            ("$kind", item.Kind.ToString().ToLowerInvariant()), ("$year", item.Year), ("$added", item.FirstAvailableAt is { } date ? ReportingDb.Date(date) : null),
            ("$size", item.EstimatedBytes), ("$overlap", overlaps)).ConfigureAwait(false);
        foreach (var image in item.Sources.Select(source => source.PosterImage).OfType<CachedImage>().DistinctBy(image => image.Key))
        {
            await ReportingDb.ExecuteAsync(connection, transaction, "INSERT INTO reporting_posters(key,title) VALUES($key,$title)", ct,
                ("$key", image.Key), ("$title", key)).ConfigureAwait(false);
        }

        foreach (var asset in item.AssetKeys.Concat(item.FileReferenceKeys).Distinct(StringComparer.Ordinal))
        {
            await ReportingDb.ExecuteAsync(connection, transaction, "INSERT INTO reporting_assets(title,asset) VALUES($id,$asset)", ct,
                ("$id", key), ("$asset", asset)).ConfigureAwait(false);
        }

        await ForKeysAsync("SELECT id FROM documents WHERE type='Protection' AND id>$after ORDER BY id LIMIT 128",
            async id =>
            {
                var rule = (await ReportingDb.ReadAsync<Protection>(connection, transaction,
                    "SELECT json FROM documents WHERE type='Protection' AND id=$id", ct, ("$id", id)).ConfigureAwait(false)).Single();
                await MatchRuleAsync(item, rule, ct).ConfigureAwait(false);
                await MatchScopeRuleAsync(item.Key, rule, ct).ConfigureAwait(false);
            }, ct).ConfigureAwait(false);
    }

    private async Task RefreshRuleAsync(string id, CancellationToken ct)
    {
        await ReportingDb.ExecuteAsync(connection, transaction, "DELETE FROM reporting_protections WHERE rule=$id", ct, ("$id", id)).ConfigureAwait(false);
        var rule = (await ReportingDb.ReadAsync<Protection>(connection, transaction,
            "SELECT json FROM documents WHERE type='Protection' AND id=$id", ct, ("$id", id)).ConfigureAwait(false)).SingleOrDefault();
        if (rule is null)
        {
            return;
        }

        await ForKeysAsync("SELECT id FROM reporting_titles WHERE id>$after ORDER BY id LIMIT 128", async key =>
        {
            var title = (await ReportingDb.ReadAsync<CatalogTitle>(connection, transaction,
                "SELECT json FROM reporting_titles WHERE id=$id", ct, ("$id", key)).ConfigureAwait(false)).Single();
            await MatchRuleAsync(title, rule, ct).ConfigureAwait(false);
            await MatchScopeRuleAsync(title.Key, rule, ct).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
    }

    private async Task MatchScopeRuleAsync(string root, Protection rule, CancellationToken ct)
    {
        await using var command = ReportingDb.Command(connection, transaction,
            "SELECT json FROM reporting_tv_discovery WHERE root=$root AND id<>$root", ("$root", root));
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var scope = JsonSerializer.Deserialize<CatalogTitle>(reader.GetString(0), ModelJson.Options)!;
            await MatchRuleAsync(scope with { Aliases = [.. scope.Aliases, root] }, rule, ct).ConfigureAwait(false);
        }
    }

    private Task MatchRuleAsync(CatalogTitle title, Protection rule, CancellationToken ct) =>
        ProtectionService.ItemKeys(rule).Any(key => CleanupScopes.Overlaps(title, key)) || rule.Rule is not null && ProtectionService.Matches(rule.Rule, title)
            ? ReportingDb.ExecuteAsync(connection, transaction, "INSERT OR IGNORE INTO reporting_protections(title,rule) VALUES($title,$rule)", ct,
                ("$title", title.Key), ("$rule", rule.Id)) : Task.CompletedTask;

    private async Task RefreshAllEventsAsync(CancellationToken ct)
    {
        Metrics.GlobalEventRefreshes++;
        // Include removed partitions so deletion/disabled connections cannot leave obsolete summaries behind.
        string afterServer = "", afterItem = "";
        while (true)
        {
            await using var command = ReportingDb.Command(connection, transaction, """
                                                                                   SELECT server,item FROM (
                                                                                     SELECT json_extract(json,'$.mediaServerConnectionId') server,json_extract(json,'$.externalItemId') item FROM documents WHERE type='PlayEvent'
                                                                                     UNION SELECT server,item FROM reporting_events
                                                                                   ) WHERE (server,item)>($server,$item) ORDER BY server,item LIMIT 128
                                                                                   """, ("$server", afterServer), ("$item", afterItem));
            var batch = new List<(string Server, string Item)>();
            await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    batch.Add((reader.GetString(0), reader.GetString(1)));
                }
            }
            if (batch.Count == 0)
            {
                break;
            }

            foreach (var (server, item) in batch)
            {
                await RefreshPartitionAsync(server, item, ct, true).ConfigureAwait(false);
            }

            (afterServer, afterItem) = batch[^1];
        }
    }

    private async Task RefreshPartitionAsync(string serverId, string itemId, CancellationToken ct, bool force = false)
    {
        Metrics.Partitions++;
        using var activity = ReportingActivity.Source.StartActivity("reporting.history.partition");
        activity?.SetTag("reporting.force", force);
        var rewritten = 0;
        await ReportingDb.ExecuteAsync(connection, transaction, """
            DELETE FROM reporting_daily WHERE server=$server AND item=$item;
            DELETE FROM reporting_totals WHERE server=$server AND item=$item;
            """, ct, ("$server", serverId), ("$item", itemId)).ConfigureAwait(false);
        await ReportingDb.ExecuteAsync(connection, transaction, """
            INSERT OR REPLACE INTO reporting_history(server,item,title,last)
            SELECT $server,$item,coalesce((SELECT title FROM reporting_items WHERE connection=$server AND external=$item LIMIT 1),(SELECT title FROM reporting_membership WHERE source=$source)),
              max(coalesce(julianday(json_extract(json,'$.endedAt')),julianday(json_extract(json,'$.startedAt'))))
            FROM documents WHERE type='PlayEvent' AND json_extract(json,'$.mediaServerConnectionId')=$server AND json_extract(json,'$.externalItemId')=$item
              AND coalesce(json_extract(json,'$.contentIdentityMismatch'),0)=0
            """, ct, ("$server", serverId), ("$item", itemId), ("$source", Identity.For(serverId, itemId))).ConfigureAwait(false);
        await ReportingDb.ExecuteAsync(connection, transaction, """
            DELETE FROM reporting_history_people WHERE server=$server AND item=$item;
            INSERT INTO reporting_history_people(server,item,person,title,last)
            SELECT $server,$item,a.person,coalesce((SELECT title FROM reporting_items WHERE connection=$server AND external=$item LIMIT 1),
              (SELECT title FROM reporting_membership WHERE source=$source)),
              max(coalesce(julianday(json_extract(d.json,'$.endedAt')),julianday(json_extract(d.json,'$.startedAt'))))
            FROM documents d JOIN reporting_accounts a ON a.connection=json_extract(d.json,'$.connectionId') AND a.external=json_extract(d.json,'$.externalUserId')
            WHERE d.type='PlayEvent' AND json_extract(d.json,'$.mediaServerConnectionId')=$server AND json_extract(d.json,'$.externalItemId')=$item
              AND coalesce(json_extract(d.json,'$.contentIdentityMismatch'),0)=0 GROUP BY a.person;
            """, ct, ("$server", serverId), ("$item", itemId), ("$source", Identity.For(serverId, itemId))).ConfigureAwait(false);
        var connections = await ConnectionsAsync(ct).ConfigureAwait(false);
        var server = connections.SingleOrDefault(c => c.Id == serverId && c.Enabled);
        if (server is null)
        {
            await ReportingDb.ExecuteAsync(connection, transaction, "DELETE FROM reporting_events WHERE server=$server AND item=$item", ct,
                ("$server", serverId), ("$item", itemId)).ConfigureAwait(false);
            return;
        }
        var sources = await ReportingDb.ReadAsync<SourceItem>(connection, transaction, """
            SELECT json FROM documents WHERE type='SourceItem' AND json_extract(json,'$.connectionId')=$server AND json_extract(json,'$.externalId')=$item
            """, ct, ("$server", serverId), ("$item", itemId)).ConfigureAwait(false);
        var snapshot = new LibrarySnapshot(connections, sources, [], [], [], [], [], [], [], []);
        var duration = new SessionWatchTimeCalculator(snapshot);
        var settings = (await ReportingDb.ReadAsync<AppSettings>(connection, transaction,
            "SELECT json FROM documents WHERE type='AppSettings' AND id='settings'", ct).ConfigureAwait(false)).SingleOrDefault() ?? new();
        await ReportingDb.ExecuteAsync(connection, transaction, "CREATE TEMP TABLE IF NOT EXISTS reporting_selection(id TEXT PRIMARY KEY,json TEXT NOT NULL); DELETE FROM reporting_selection;", ct).ConfigureAwait(false);
        await ReportingDb.ExecuteAsync(connection, transaction, "INSERT INTO reporting_selection " + ReportingSchema.SelectedPartition, ct,
            ("$server", serverId), ("$item", itemId), ("$jellyfin", server.Kind == ProviderKind.Jellyfin)).ConfigureAwait(false);
        await ReportingDb.ExecuteAsync(connection, transaction, """
            DELETE FROM reporting_events WHERE server=$server AND item=$item AND NOT EXISTS(SELECT 1 FROM reporting_selection s WHERE s.id=reporting_events.id);
            """, ct, ("$server", serverId), ("$item", itemId)).ConfigureAwait(false);
        await using var selected = ReportingDb.Command(connection, transaction, """
                                                                                SELECT s.id,s.json FROM reporting_selection s LEFT JOIN reporting_events e ON e.id=s.id
                                                                                WHERE $force OR e.id IS NULL OR e.json<>s.json ORDER BY s.id
                                                                                """, ("$force", force));
        // SQLite performs precedence and session grouping; only one history record is deserialized at a time.
        await using (var reader = await selected.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var json = reader.GetString(1);
                var play = JsonSerializer.Deserialize<PlayEvent>(json, ModelJson.Options)!;
                Metrics.RewrittenEvents++;
                rewritten++;
                var time = duration.Calculate([play]);
                var started = ReportingDb.Date(play.StartedAt);
                await ReportingDb.ExecuteAsync(connection, transaction, """
                    INSERT OR REPLACE INTO reporting_events(id,server,item,connection,person,title,started,day,evidence,qualified,title_qualified,completions,known,runtime,activity,missing,json)
                    VALUES($id,$server,$item,$connection,
                      (SELECT person FROM reporting_accounts WHERE connection=$connection AND external=$user),
                      coalesce((SELECT title FROM reporting_items WHERE connection=$server AND external=$item LIMIT 1),(SELECT title FROM reporting_membership WHERE source=$source)),
                      $started,$day,$evidence,$qualified,$titleQualified,$completions,$known,$runtime,$activity,$missing,$json)
                    """, ct, ("$id", play.Id), ("$server", serverId), ("$item", itemId), ("$connection", play.ConnectionId),
                    ("$user", play.ExternalUserId), ("$source", Identity.For(serverId, itemId)), ("$started", started), ("$day", play.StartedAt.UtcDateTime.Date.Ticks / TimeSpan.TicksPerDay),
                    ("$evidence", play.Evidence.ToString().ToLowerInvariant()), ("$qualified", play.ActiveSeconds >= settings.MinimumPlaySeconds),
                    ("$titleQualified", play.Evidence != EvidenceKind.NativeHistory && play.ActiveSeconds >= settings.MinimumPlaySeconds),
                    ("$completions", play.Evidence != EvidenceKind.NativeHistory && play.ProgressPercent >= 90),
                    ("$known", time.KnownHours), ("$runtime", time.EstimatedHours is { } estimate && time.ActivityEstimatedPlays == 0 ? estimate : null),
                    ("$activity", time.ActivityEstimatedHours), ("$missing", time.MissingDurationPlays), ("$json", json)).ConfigureAwait(false);
            }
        }
        await ReportingDb.ExecuteAsync(connection, transaction, """
            UPDATE reporting_events AS e SET person=(SELECT a.person FROM reporting_accounts a
              WHERE a.connection=e.connection AND a.external=json_extract(e.json,'$.externalUserId'))
            WHERE e.server=$server AND e.item=$item AND e.person IS NOT (SELECT a.person FROM reporting_accounts a
              WHERE a.connection=e.connection AND a.external=json_extract(e.json,'$.externalUserId'));
            INSERT INTO reporting_daily
            SELECT server,item,coalesce(person,''),coalesce(title,''),day,count(*),sum(qualified),sum(title_qualified),
              sum(evidence='nativehistory'),sum(completions),sum(known),count(known),sum(runtime),count(runtime),sum(activity),count(activity),sum(missing),max(started)
            FROM reporting_events WHERE server=$server AND item=$item GROUP BY server,item,person,title,day;
            INSERT INTO reporting_totals
            SELECT server,item,person,title,0,sum(records),sum(plays),sum(title_plays),sum(native),sum(completions),
              sum(known),sum(known_n),sum(runtime),sum(runtime_n),sum(activity),sum(activity_n),sum(missing),max(last)
            FROM reporting_daily WHERE server=$server AND item=$item GROUP BY server,item,person,title;
            DELETE FROM reporting_selection;
            """, ct, ("$server", serverId), ("$item", itemId)).ConfigureAwait(false);
        activity?.SetTag("reporting.events.rewritten", rewritten);
    }


    private Task RefreshBatchAsync(string id, CancellationToken ct) => ReportingDb.ExecuteAsync(connection, transaction, """
        DELETE FROM reporting_uncertain WHERE batch=$id;
        INSERT INTO reporting_uncertain(item,batch)
        SELECT json_extract(t.value,'$.itemKey'),d.id FROM documents d,json_each(d.json,'$.targets') t
        WHERE d.type='CleanupBatch' AND d.id=$id AND json_extract(t.value,'$.status')='uncertain';
        """, ct, ("$id", id));

    private async Task RefreshUsageAsync(CancellationToken ct, string? id = null)
    {
        if (id is null)
        {
            Metrics.GlobalUsageRefreshes++;
        }
        using var activity = ReportingActivity.Source.StartActivity("reporting.usage");
        await ReportingDb.ExecuteAsync(connection, transaction, $"""
        DELETE FROM reporting_counters{(id is null ? "" : " WHERE id=$id")};
        INSERT INTO reporting_counters
        SELECT d.id,json_extract(d.json,'$.connectionId'),a.person,coalesce(i.title,m.title),json_extract(d.json,'$.playCount'),
          julianday(json_extract(d.json,'$.lastPlayedAt')),json_extract(d.json,'$.hasResumePosition'),coalesce(json_extract(c.json,'$.enabled'),0)
        FROM documents d LEFT JOIN reporting_accounts a ON a.connection=json_extract(d.json,'$.connectionId') AND a.external=json_extract(d.json,'$.externalUserId')
        LEFT JOIN reporting_items i ON i.connection=json_extract(d.json,'$.connectionId') AND i.external=json_extract(d.json,'$.externalItemId')
        LEFT JOIN reporting_membership m ON i.title IS NULL AND m.source=reporting_key(json_extract(d.json,'$.connectionId'),json_extract(d.json,'$.externalItemId'))
        LEFT JOIN documents c ON c.type='Connection' AND c.id=json_extract(d.json,'$.connectionId') WHERE d.type='UsageCounter'{(id is null ? "" : " AND d.id=$id")};
        """, ct, ("$id", id)).ConfigureAwait(false);
    }

    private async Task RefreshPeopleAsync(CancellationToken ct)
    {
        using var activity = ReportingActivity.Source.StartActivity("reporting.people");
        await ReportingDb.ExecuteAsync(connection, transaction,
            "DELETE FROM reporting_people WHERE NOT EXISTS(SELECT 1 FROM documents d WHERE d.type='Person' AND d.id=reporting_people.id)", ct).ConfigureAwait(false);
        await ForKeysAsync("SELECT id FROM documents WHERE type='Person' AND id>$after ORDER BY id LIMIT 128", id => RefreshPersonAsync(id, ct), ct).ConfigureAwait(false);
    }

    private async Task RefreshPersonAsync(string id, CancellationToken ct)
    {
        var person = (await ReportingDb.ReadAsync<Person>(connection, transaction,
            "SELECT json FROM documents WHERE type='Person' AND id=$id", ct, ("$id", id)).ConfigureAwait(false)).SingleOrDefault();
        if (person is null)
        {
            return;
        }

        if (person.MergedIntoId is not null)
        {
            await ReportingDb.ExecuteAsync(connection, transaction, "DELETE FROM reporting_people WHERE id=$id", ct, ("$id", id)).ConfigureAwait(false);
            return;
        }
        var accounts = await ReportingDb.ReadAsync<ExternalUser>(connection, transaction, """
                SELECT DISTINCT d.json FROM reporting_accounts a JOIN documents d ON d.type='ExternalUser' AND d.id=a.account WHERE a.person=$id ORDER BY d.id
                """, ct, ("$id", id)).ConfigureAwait(false);
        await using var evidence = ReportingDb.Command(connection, transaction, """
                                                                                SELECT EXISTS(SELECT 1 FROM reporting_accounts a JOIN documents e ON e.type='PlayEvent'
                                                                                  AND json_extract(e.json,'$.connectionId')=a.connection AND json_extract(e.json,'$.externalUserId')=a.external WHERE a.person=$id)
                                                                                OR EXISTS(SELECT 1 FROM reporting_counters WHERE person=$id AND (plays>0 OR last IS NOT NULL OR resume=1))
                                                                                OR EXISTS(SELECT 1 FROM reporting_accounts a JOIN documents r ON r.type='MediaRequest'
                                                                                  AND json_extract(r.json,'$.connectionId')=a.connection AND json_extract(r.json,'$.externalUserId')=a.external WHERE a.person=$id)
                                                                                OR EXISTS(SELECT 1 FROM documents w,json_each(w.json,'$.users') u JOIN reporting_accounts a
                                                                                  ON a.connection=json_extract(w.json,'$.connectionId') AND a.external=json_extract(u.value,'$.externalUserId')
                                                                                  WHERE w.type='ServerWatchTime' AND a.person=$id AND (json_extract(u.value,'$.movieSeconds')>0 OR json_extract(u.value,'$.seriesSeconds')>0))
                                                                                """, ("$id", id));
        var hasEvidence = Convert.ToInt64(await evidence.ExecuteScalarAsync(ct).ConfigureAwait(false)) != 0;
        var visible = ImportedPerson.IsVisible(person, accounts, hasEvidence);
        var display = person with
        {
            Name = ImportedPerson.DisplayName(person, accounts)
        };
        await ReportingDb.ExecuteAsync(connection, transaction, """
                INSERT INTO reporting_people(id,json,name,search,visible) VALUES($id,$json,$name,$search,$visible)
                ON CONFLICT(id) DO UPDATE SET json=excluded.json,name=excluded.name,search=excluded.search,visible=excluded.visible
                """, ct, ("$id", id), ("$json", JsonSerializer.Serialize(display, ModelJson.Options)), ("$name", display.Name.ToUpperInvariant()),
            ("$search", string.Join(' ', new[] { display.Name, display.Email }.Concat(accounts.SelectMany(a => new[] { a.Name, a.Email }))).ToUpperInvariant()),
            ("$visible", visible)).ConfigureAwait(false);
    }

    private Task<Connection[]> ConnectionsAsync(CancellationToken ct) => ReportingDb.ReadAsync<Connection>(connection, transaction,
        "SELECT json FROM documents WHERE type='Connection' ORDER BY id", ct);

    private async Task ForKeysAsync(string sql, Func<string, Task> apply, CancellationToken ct)
    {
        var after = "";
        while (true)
        {
            var keys = await ReportingDb.KeysAsync(connection, transaction, sql, ct, ("$after", after)).ConfigureAwait(false);
            if (keys.Length == 0)
            {
                return;
            }

            foreach (var key in keys)
            {
                await apply(key).ConfigureAwait(false);
            }

            after = keys[^1];
        }
    }
}
