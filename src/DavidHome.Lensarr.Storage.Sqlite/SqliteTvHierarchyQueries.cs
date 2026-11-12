using System.Text.Json;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>Searches and pages child metadata before loading bounded episode inventories or aggregating evidence.</summary>
public sealed class SqliteTvHierarchyQueries(string path) : ITvHierarchyQueries
{
    private readonly string connectionString = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly }.ToString();
    private const string Children = """
        SELECT s.id,s.json,coalesce(json_extract(s.json,'$.seasonNumber'),-1) season,
          coalesce(json_extract(s.json,'$.episodeNumber'),-1) episode,
          CASE WHEN json_extract(s.json,'$.seasonNumber')>=0 AND json_extract(s.json,'$.episodeNumber')>0
            THEN json_extract(s.json,'$.seasonNumber')||':'||json_extract(s.json,'$.episodeNumber') ELSE s.id END member
        FROM reporting_items i JOIN documents s ON s.type='SourceItem' AND s.id=i.id
        JOIN documents c ON c.type='Connection' AND c.id=i.connection
        WHERE i.title=$root AND json_extract(s.json,'$.kind')='episode' AND json_extract(c.json,'$.enabled')=1
        """ + " ";

    /// <inheritdoc />
    public async Task<CursorPage<TvHierarchyNode>> ReadAsync(string titleKey, int? season, bool episodes, ListingRequest request, CleanupPolicy? policy, CancellationToken ct)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await ReportingDb.ConfigureAsync(connection, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        return await ReadPageAsync(connection, transaction, titleKey, season, episodes, request, policy, ct).ConfigureAwait(false);
    }

    internal static async Task<CursorPage<TvHierarchyNode>> ReadPageAsync(SqliteConnection connection, SqliteTransaction transaction,
        string titleKey, int? season, bool episodes, ListingRequest request, CleanupPolicy? policy, CancellationToken ct, string? exactNode = null)
    {
        if (policy is not null)
        {
            CleanupService.Validate(policy);
            if (request.Days is not null)
            {
                throw new ReportingException("Cleanup uses all retained playback evidence.");
            }
        }
        var scope = "tv:" + titleKey + ":" + episodes + ":" + season + JsonSerializer.Serialize(policy, ModelJson.Options);
        var cursor = new ListingCursor(request, scope, [new("season"), new("episode"), new("node")]);
        var root = (await ReportingDb.ReadAsync<CatalogTitle>(connection, transaction,
            "SELECT json FROM reporting_titles WHERE id=$id AND kind='series'", ct, ("$id", titleKey)).ConfigureAwait(false)).SingleOrDefault()
            ?? throw new ReportingException("Series not found.", 404);
        var connections = await ReportingDb.ReadAsync<Connection>(connection, transaction, "SELECT json FROM documents WHERE type='Connection'", ct).ConfigureAwait(false);
        var settings = (await ReportingDb.ReadAsync<AppSettings>(connection, transaction,
            "SELECT json FROM documents WHERE type='AppSettings' AND id='settings'", ct).ConfigureAwait(false)).SingleOrDefault() ?? new();
        await using var command = ReportingDb.Command(connection, transaction, "");
        if (policy is not null)
        {
            ReportingTvPolicy.Configure(connection, policy, cursor.AsOf);
        }
        var policyPrefix = policy is null ? "" : ReportingTvPolicy.ForRoots("root=$root") + ",";
        var policyFilter = policy is null || request.ShowBlocked ? "" : " AND EXISTS(SELECT 1 FROM reporting_tv_nodes catalog_node JOIN policy_rows p ON p.id=catalog_node.id " +
            "WHERE catalog_node.root=$root AND catalog_node.season=groups.season AND catalog_node.kind='" + (episodes ? "episode" : "season") + "' " +
            (episodes ? "AND catalog_node.member=groups.node " : "") + "AND " + ReportingTvPolicy.Visible("p") + ")";
        command.CommandText = "WITH " + policyPrefix + " children AS (" + Children + """
            AND json_extract(s.json,'$.available')=1
            AND ($libraries='[]' OR i.connection||':'||json_extract(s.json,'$.libraryId') IN (SELECT value FROM json_each($libraries)))
            ), groups AS (
            """ + (episodes ? """
            SELECT season,episode,member node,count(*) copies,count(DISTINCT member) episodes,
              max(instr(upper(json_extract(json,'$.title')),$search)>0) matches
            FROM children WHERE season=$season GROUP BY season,episode,member
            """ : """
            SELECT season,-1 episode,cast(season AS TEXT) node,count(*) copies,count(DISTINCT member) episodes,
              max(instr(upper(json_extract(json,'$.title')),$search)>0) matches FROM children GROUP BY season
            """) + $"""
            ) SELECT *,{cursor.Columns} FROM groups WHERE {cursor.Predicate(command)} AND ($exact IS NULL OR node=$exact)
              AND ($search='' OR matches OR instr(upper(CASE WHEN season=0 THEN 'Specials' WHEN season<0 THEN 'Season not provided' ELSE 'Season '||season END),$search)>0)
            {policyFilter} ORDER BY {cursor.OrderBy} LIMIT $limit
            """;
        cursor.AddPeriod(command, request);
        command.Parameters.AddWithValue("$exact", (object?)exactNode ?? DBNull.Value);
        command.Parameters.AddWithValue("$root", titleKey);
        command.Parameters.AddWithValue("$libraries", JsonSerializer.Serialize(policy?.LibraryIds ?? []));
        command.Parameters.AddWithValue("$season", season ?? -1);
        command.Parameters.AddWithValue("$search", request.Search?.Trim().ToUpperInvariant() ?? "");
        var groups = new List<(int Season, int Episode, string Node, int Copies, int Count, string Cursor)>();
        await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                groups.Add((Convert.ToInt32(reader["season"]), Convert.ToInt32(reader["episode"]), (string)reader["node"],
                    Convert.ToInt32(reader["copies"]), Convert.ToInt32(reader["episodes"]), cursor.Encode(cursor.Boundary(reader))));
            }
        }
        var more = groups.Count > request.PageSize;
        var result = new List<TvHierarchyNode>();
        var protections = await ReportingDb.ReadAsync<Protection>(connection, transaction, "SELECT json FROM documents WHERE type='Protection'", ct).ConfigureAwait(false);
        var keeps = await ReportingDb.ReadAsync<KeepRequest>(connection, transaction, "SELECT json FROM documents WHERE type='KeepRequest' AND json_extract(json,'$.status')='pending'", ct).ConfigureAwait(false);
        var uncertain = (await ReportingDb.KeysAsync(connection, transaction, "SELECT DISTINCT item FROM reporting_uncertain", ct).ConfigureAwait(false)).ToHashSet();
        var duplicates = (await ReportingDb.KeysAsync(connection, transaction,
            "SELECT a.asset FROM reporting_assets a WHERE a.title=$root AND EXISTS(SELECT 1 FROM reporting_assets b WHERE b.asset=a.asset AND b.title<>a.title)", ct, ("$root", titleKey)).ConfigureAwait(false)).ToHashSet();
        var scopeRows = new List<TvScopeRow>();
        var groupScopes = new Dictionary<(int Season, string Member), string>();
        await using (var metadata = ReportingDb.Command(connection, transaction, """
            SELECT d.*,n.member FROM json_each($groups) g JOIN reporting_tv_nodes n
              ON n.root=$root AND n.season=json_extract(g.value,'$.season') AND n.kind=$kind
                AND ($episodes=0 OR n.member=json_extract(g.value,'$.member'))
            JOIN reporting_tv_discovery d ON d.id=n.id
            """, ("$groups", JsonSerializer.Serialize(groups.Take(request.PageSize).Select(group => new { season = group.Season, member = group.Node }))),
            ("$root", titleKey), ("$kind", episodes ? "episode" : "season"), ("$episodes", episodes)))
        {
            await using var reader = await metadata.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var row = ReportingTvScopeMetadata.Read(reader);
                scopeRows.Add(row);
                groupScopes[(Convert.ToInt32(reader["season"]), episodes ? (string)reader["member"] : Convert.ToString(reader["season"], System.Globalization.CultureInfo.InvariantCulture)!)] = row.Key;
            }
        }
        var policyDecisions = await ReportingTvPolicy.ReadAsync(connection, transaction, [.. scopeRows], policy, cursor.AsOf, ct).ConfigureAwait(false);
        foreach (var group in groups.Take(request.PageSize))
        {
            var selected = await ReportingDb.ReadAsync<SourceItem>(connection, transaction,
                "WITH children AS (" + Children + ") SELECT json FROM children WHERE season=$season AND ($node IS NULL OR member=$node) AND json_extract(json,'$.available')=1 AND ($libraries='[]' OR json_extract(json,'$.connectionId')||':'||json_extract(json,'$.libraryId') IN (SELECT value FROM json_each($libraries))) ORDER BY id LIMIT 201",
                ct, ("$root", titleKey), ("$season", group.Season), ("$node", episodes ? group.Node : null), ("$libraries", JsonSerializer.Serialize(policy?.LibraryIds ?? []))).ConfigureAwait(false);
            var bounded = group.Copies <= 200 && group.Count <= 200;
            var known = group.Season >= 0 && selected.All(leaf => leaf.EpisodeNumber is > 0);
            var closure = await ReportingDb.ReadAsync<SourceItem>(connection, transaction, """
                SELECT DISTINCT s.json FROM json_each($selected) p JOIN reporting_tv_files f ON f.root=$root AND f.path=p.value
                JOIN documents s ON s.type='SourceItem' AND s.id=f.source WHERE json_extract(s.json,'$.available')=1 LIMIT 401
                """, ct, ("$root", titleKey), ("$selected", JsonSerializer.Serialize(selected.SelectMany(source => source.Files).Select(file => file.Path.Replace('\\', '/')).Distinct()))).ConfigureAwait(false);
            var roots = root.Sources.Where(source => policy?.LibraryIds is not { Length: > 0 } || policy.LibraryIds.Contains(source.ConnectionId + ":" + source.LibraryId)).ToArray();
            var catalog = root with { Leaves = selected.Concat(closure).DistinctBy(leaf => leaf.Id).ToArray() };
            var item = known && bounded ? CleanupScopes.Build(catalog, roots, selected, connections,
                episodes ? CleanupScopeKind.Episode : CleanupScopeKind.Season, group.Season, episodes ? group.Episode : null) :
                root with
                {
                    Key = titleKey + "~unmapped~" + group.Node,
                    ParentTitleKey = titleKey,
                    ScopeKind = episodes ? CleanupScopeKind.Episode : CleanupScopeKind.Season,
                    SeasonNumber = group.Season < 0 ? null : group.Season,
                    EpisodeNumber = group.Episode < 0 ? null : group.Episode,
                    Title = episodes ? selected.FirstOrDefault()?.Title ?? "Episode" : group.Season < 0 ? "Season not provided" : "Season " + group.Season,
                    ScopeReasons = [!bounded ? "This scope exceeds 200 episode source items. Choose a smaller finite selection." : "Numbering is unknown; this scope cannot be certified for selective deletion."],
                    Sources = selected,
                    Leaves = selected,
                    AssetKeys = [],
                    EpisodeCount = group.Count
                };
            var children = known && bounded ? selected.GroupBy(leaf => (leaf.SeasonNumber, leaf.EpisodeNumber)).Select(member =>
                CleanupScopes.Build(catalog, roots, member.ToArray(), connections, CleanupScopeKind.Episode, member.Key.SeasonNumber, member.Key.EpisodeNumber)).ToArray() : [];
            if (!episodes && policy is not null && known && bounded)
            {
                var blocked = new List<string>();
                foreach (var member in selected.GroupBy(leaf => (leaf.SeasonNumber, leaf.EpisodeNumber)))
                {
                    var child = children.Single(child => child.SeasonNumber == member.Key.SeasonNumber && child.EpisodeNumber == member.Key.EpisodeNumber);
                    child = child with { ScopeReasons = child.ScopeReasons.Where(reason => !reason.StartsWith("A selected file also", StringComparison.Ordinal)).ToArray() };
                    var facts = await MetricsAsync(connection, transaction, member.ToArray(), child, request, cursor, ct).ConfigureAwait(false);
                    var decision = CleanupService.Assess(facts, connections, protections, settings, policy, keeps, cursor.AsOf, duplicates, uncertain);
                    if (!decision.Eligible)
                    {
                        blocked.Add(CleanupScopes.Label(member.First()) + ": " + string.Join("; ", decision.Reasons));
                    }
                }
                item = item with { ScopeReasons = [.. item.ScopeReasons, .. blocked] };
            }
            if (policy is not null && !policy.Kinds.Contains(item.Kind))
            {
                item = item with { ScopeReasons = [.. item.ScopeReasons, "This media kind is excluded by the captured policy."] };
            }
            var metric = await MetricsAsync(connection, transaction, selected, item, request, cursor, ct).ConfigureAwait(false);
            if (groupScopes.TryGetValue((group.Season, group.Node), out var indexedKey))
            {
                var completeMetrics = await ReportingTvMetrics.ReadAsync(connection, transaction, [indexedKey], request, policy, cursor, ct).ConfigureAwait(false);
                metric = completeMetrics[indexedKey] with { Item = item with { EstimatedBytes = completeMetrics[indexedKey].Item.EstimatedBytes } };
            }
            var candidate = policy is null ? new CleanupCandidate(metric, false, item.ScopeReasons) :
                CleanupService.Assess(metric, connections, protections, settings, policy, keeps, cursor.AsOf, duplicates, uncertain);
            var policyKey = groupScopes.GetValueOrDefault((group.Season, group.Node)) ?? "";
            if (policy is not null && policyDecisions.TryGetValue(policyKey, out var policyDecision))
            {
                candidate = candidate with { Eligibility = policyDecision };
                if (policyDecision.PolicyEligible == false || policyDecision.AncestorPolicyEligible == false)
                {
                    candidate = candidate with
                    {
                        Eligible = false,
                        Reasons = [.. candidate.Reasons, .. policyDecision.AncestorReasons.Select(reason => "Excluded by ancestor cleanup policy: " + reason.Message)]
                    };
                }
            }
            result.Add(new TvHierarchyNode
            {
                Key = item.Key,
                SeasonNumber = item.SeasonNumber,
                EpisodeNumber = item.EpisodeNumber,
                EpisodeCount = group.Count,
                Complete = bounded && known && closure.Length <= 400,
                SourceItemIds = bounded ? selected.Select(leaf => leaf.Id).Order().ToArray() : [],
                EpisodeKeys = bounded && known ? selected.Select(leaf => CleanupScopes.Key(titleKey, leaf.SeasonNumber!.Value, leaf.EpisodeNumber!.Value)).Distinct().Order().ToArray() : [],
                EpisodeFingerprints = children.ToDictionary(child => child.Key, child => child.Fingerprint),
                EpisodeAssets = children.ToDictionary(child => child.Key, child => child.AssetKeys),
                AssetKeys = item.AssetKeys,
                SourceLabels = connections.Where(connection => roots.Any(source => source.ConnectionId == connection.Id))
                    .ToDictionary(connection => connection.Id, connection => connection.Name),
                Candidate = candidate
            });
        }
        return new([.. result], more, more ? groups[request.PageSize - 1].Cursor : null, request.PageSize);
    }

    /// <inheritdoc />
    public async Task<string[]> MembershipAsync(string titleKey, int season, int? episode, CancellationToken ct)
    {
        if (season < 0 || episode is < 1)
        {
            throw new ReportingException("Choose an exact catalog season/episode scope.");
        }
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        var sources = await ReportingDb.ReadAsync<SourceItem>(connection, transaction,
            "WITH children AS (" + Children + ") SELECT json FROM children WHERE season=$season AND ($episode IS NULL OR episode=$episode) ORDER BY id LIMIT 201",
            ct, ("$root", titleKey), ("$season", season), ("$episode", episode)).ConfigureAwait(false);
        if (sources.Length is < 1 or > 200)
        {
            throw new ReportingException("The complete season membership is unavailable or exceeds 200 source items. Choose one episode or view series history.", 409);
        }
        return sources.Select(source => source.Id).Order().ToArray();
    }

    private static async Task<TitleMetrics> MetricsAsync(SqliteConnection connection, SqliteTransaction transaction, SourceItem[] sources,
        CatalogTitle item, ListingRequest request, ListingCursor cursor, CancellationToken ct)
    {
        await using var command = ReportingDb.Command(connection, transaction, "");
        command.CommandText = "WITH chosen AS (SELECT json_extract(value,'$.connectionId') connection,json_extract(value,'$.externalId') external FROM json_each($sources))," +
            ReportingTvMetrics.SourcePeriod + """
            , counters AS (
              SELECT sum(json_extract(u.json,'$.playCount')) provider,max(julianday(json_extract(u.json,'$.lastPlayedAt'))) last,
                max(json_extract(u.json,'$.hasResumePosition')) resume FROM documents u JOIN chosen c
                ON c.connection=json_extract(u.json,'$.connectionId') AND c.external=json_extract(u.json,'$.externalItemId') WHERE u.type='UsageCounter'
            ), history AS (SELECT max(h.last) last FROM reporting_history h JOIN chosen c ON c.connection=h.server AND c.external=h.item)
            SELECT sum(title_plays) plays,sum(native) native,sum(completions) completions,sum(known) known,sum(known_n) known_n,
              sum(runtime) runtime,sum(runtime_n) runtime_n,sum(activity) activity,sum(activity_n) activity_n,sum(missing) missing,
              count(DISTINCT CASE WHEN person<>'' AND (title_plays>0 OR native>0) THEN person END) viewers,
              CASE WHEN $all THEN (SELECT provider FROM counters) END provider,(SELECT resume FROM counters) resume,
              max(coalesce((SELECT last FROM history),-1e100),coalesce((SELECT last FROM counters),-1e100)) last FROM period
            """;
        cursor.AddPeriod(command, request);
        command.Parameters.AddWithValue("$sources", JsonSerializer.Serialize(sources.Select(source => new { connectionId = source.ConnectionId, externalId = source.ExternalId })));
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await reader.ReadAsync(ct).ConfigureAwait(false);
        return new TitleMetrics
        {
            Item = item,
            Plays = ReportingMetrics.Number(reader, "plays"),
            NativeHistoryPlays = ReportingMetrics.Number(reader, "native"),
            ProviderPlayCount = reader["provider"] is DBNull ? null : ReportingMetrics.Number(reader, "provider"),
            WatchTime = ReportingMetrics.Watch(reader),
            UniqueViewers = ReportingMetrics.Number(reader, "viewers"),
            Completions = ReportingMetrics.Number(reader, "completions"),
            LastPlayedAt = ReportingMetrics.Last(reader, "last"),
            HasResumePosition = ReportingMetrics.Number(reader, "resume") > 0
        };
    }
}
