using System.Text.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

internal static class ReportingTvPolicy
{
    internal const long UnknownMask = (long)(CleanupPolicyFailure.PlaybackDateUnknown | CleanupPolicyFailure.SizeUnknown);

    internal static void Configure(SqliteConnection connection, CleanupPolicy policy, DateTimeOffset now, Action<DateTimeOffset>? timeBoundary = null)
    {
        connection.CreateFunction("tv_now", () => ReportingDb.Date(now), isDeterministic: true);
        connection.CreateFunction("tv_scope_root", (string key) => CleanupScopes.ParentKey(key), isDeterministic: true);
        connection.CreateFunction("tv_intersects", (string left, string right) => CleanupScopes.Intersects(left, right), isDeterministic: true);
        connection.CreateFunction("tv_policy", (string kind, double? added, double? last, long? recorded, long? provider, long? resume, long? size) =>
        {
            var facts = new CleanupPolicyFacts(kind == "movie" ? MediaKind.Movie : MediaKind.Series,
                Date(added) ?? DateTimeOffset.MinValue, Date(last), checked((int)(recorded ?? 0)),
                provider is null ? null : checked((int)provider.Value), resume > 0, size);
            timeBoundary?.Invoke(CleanupReviewFreshness.PolicyUntil(facts, policy, now));
            return (long)CleanupPolicyRules.Failures(facts, policy, now);
        }, isDeterministic: true);
    }

    // These are compact current metadata and summary reads, never raw event/document snapshots.
    // Parent decisions deliberately ignore display days, person and selected-copy filters.
    internal static string Cte => ForRoots("root IN (SELECT value FROM json_each($policyRoots))");

    internal static string ForRoots(string predicate, bool preparedAncestors = false, bool useUnfilteredCatalogFacts = false)
    {
        var ancestors = preparedAncestors
            ? "(SELECT id,own_flags FROM policy_decisions UNION ALL SELECT id,own_flags FROM " + PreparedCleanupReadiness.Table +
                " WHERE id NOT IN (SELECT id FROM policy_decisions))"
            : "policy_decisions";
        // Without a library restriction these facts already describe the complete catalog
        // scope. Provider/resume and season-child decisions still require current sources.
        var sourceFacts = useUnfilteredCatalogFacts
            ? "SELECT node,sum(provider) provider,max(resume) resume"
            : "SELECT node,sum(recorded) recorded,max(last) last,sum(provider) provider,max(resume) resume,\n" +
                "    max(julianday(coalesce(json_extract(json,'$.sourceAddedAt'),json_extract(json,'$.firstObservedAt')))) added";
        var added = useUnfilteredCatalogFacts ? "n.added" : "CASE WHEN $libraries='[]' THEN n.added ELSE coalesce(s.added,n.added) END";
        var last = useUnfilteredCatalogFacts ? "n.last" :
            "CASE WHEN $libraries='[]' THEN n.last WHEN n.level=0 THEN max(coalesce(h.last,-1e100),coalesce(c.last,-1e100))\n" +
                "      ELSE coalesce(s.last,-1e100) END";
        var recorded = useUnfilteredCatalogFacts ? "n.recorded" : "CASE WHEN $libraries='[]' THEN n.recorded ELSE coalesce(s.recorded,0) END";
        var size = useUnfilteredCatalogFacts ? "n.size" : "CASE WHEN $libraries='[]' THEN n.size ELSE z.size END";
        var sizesJoin = useUnfilteredCatalogFacts ? "" : " LEFT JOIN policy_sizes z ON z.node=n.id";
        var historyJoin = useUnfilteredCatalogFacts ? "" : " LEFT JOIN policy_root_history h ON h.node=n.id";
        return "policy_catalog AS MATERIALIZED (SELECT rowid,* FROM reporting_tv_discovery WHERE " + predicate + ")," + $$"""
        policy_source_keys AS (
          SELECT id,root,connection,external,library FROM reporting_tv_sources WHERE root IN (SELECT root FROM policy_catalog)
          UNION SELECT * FROM reporting_tv_root_sources WHERE root IN (SELECT root FROM policy_catalog)
          UNION SELECT * FROM reporting_tv_history_sources WHERE root IN (SELECT root FROM policy_catalog)),
        policy_members AS MATERIALIZED (
          SELECT n.id node,n.kind,s.* FROM policy_catalog n
          CROSS JOIN reporting_tv_members m CROSS JOIN reporting_tv_sources s
          WHERE m.node=n.id AND s.id=m.source AND ($libraries='[]' OR s.library IN (SELECT value FROM json_each($libraries)))
          UNION ALL
          SELECT n.id node,n.kind,s.* FROM policy_catalog n CROSS JOIN reporting_tv_sources s
          WHERE n.level=0 AND s.root=n.root AND ($libraries='[]' OR s.library IN (SELECT value FROM json_each($libraries)))
        ), policy_sources AS (
          {{sourceFacts}}
          FROM policy_members GROUP BY node
        ), policy_assets AS (
          SELECT m.node,f.asset,max(f.size) size FROM policy_members m JOIN reporting_tv_files f ON f.source=m.id GROUP BY m.node,f.asset
        ), policy_sizes AS (SELECT node,CASE WHEN count(*)=count(size) THEN sum(size) END size FROM policy_assets GROUP BY node),
        policy_root_counters AS (
          SELECT n.id node,sum(c.plays) provider,max(c.last) last,max(c.resume) resume
          FROM policy_catalog n JOIN reporting_counters c ON c.title=n.root
          WHERE n.level=0 AND ($libraries='[]' OR EXISTS(
            SELECT 1 FROM policy_source_keys source JOIN reporting_tv_counter_sources mapping ON mapping.connection=source.connection AND mapping.item=source.external
            WHERE source.root=n.root AND mapping.id=c.id
              AND source.library IN (SELECT value FROM json_each($libraries))))
          GROUP BY n.id
        ), policy_root_history AS (
          SELECT n.id node,max(h.last) last FROM policy_catalog n JOIN reporting_history h ON h.title=n.root
          WHERE n.level=0 AND ($libraries='[]' OR EXISTS(
            SELECT 1 FROM policy_source_keys source WHERE source.root=n.root AND source.connection=h.server AND source.external=h.item
              AND source.library IN (SELECT value FROM json_each($libraries))))
          GROUP BY n.id
        ), policy_safeguards AS MATERIALIZED (
          SELECT n.id,
            CASE WHEN EXISTS(SELECT 1 FROM reporting_protections p JOIN reporting_cleanup_rules d ON d.id=p.rule
              WHERE p.title=n.id AND (d.expires IS NULL OR d.expires>tv_now())) THEN 1 ELSE 0 END
            | CASE WHEN EXISTS(SELECT 1 FROM reporting_cleanup_keeps k WHERE 1=1
              AND (k.root=n.root OR k.root IN (SELECT value FROM json_each(n.json,'$.aliases')))
              AND tv_intersects(n.id,k.item)) THEN 2 ELSE 0 END
            | CASE WHEN EXISTS(SELECT 1 FROM reporting_uncertain u
              WHERE (tv_scope_root(u.item)=n.root OR tv_scope_root(u.item) IN (SELECT value FROM json_each(n.json,'$.aliases')))
              AND tv_intersects(n.id,u.item)) THEN 4 ELSE 0 END
            | CASE WHEN EXISTS(SELECT 1 FROM policy_members m JOIN reporting_cleanup_servers c ON c.id=m.connection
              WHERE m.node=n.id AND c.deletion=0) THEN 8 ELSE 0 END safety_flags
          FROM policy_catalog n
        ), policy_facts AS MATERIALIZED (
          SELECT n.rowid rowid,n.*,b.safety_flags,tv_policy(n.kind,
            {{added}},
            {{last}},
            {{recorded}},
            CASE WHEN n.level=0 THEN c.provider ELSE s.provider END,
            CASE WHEN n.level=0 THEN c.resume ELSE s.resume END,
            {{size}}) aggregate_flags
          FROM policy_catalog n JOIN policy_safeguards b ON b.id=n.id LEFT JOIN policy_sources s ON s.node=n.id{{sizesJoin}}
          LEFT JOIN policy_root_counters c ON c.node=n.id{{historyJoin}}
        ), policy_episode_assets AS (
          SELECT m.node,m.member,f.asset,max(f.size) size FROM policy_members m JOIN reporting_tv_files f ON f.source=m.id
          WHERE m.kind='season' GROUP BY m.node,m.member,f.asset
        ), policy_episode_sizes AS (
          SELECT node,member,CASE WHEN count(*)=count(size) THEN sum(size) END size FROM policy_episode_assets GROUP BY node,member
        ), policy_episode_facts AS (
          SELECT m.node,m.member,tv_policy('episode',
            max(julianday(coalesce(json_extract(m.json,'$.sourceAddedAt'),json_extract(m.json,'$.firstObservedAt')))),
            max(m.last),sum(m.recorded),sum(m.provider),max(m.resume),z.size) flags
          FROM policy_members m LEFT JOIN policy_episode_sizes z ON z.node=m.node AND z.member=m.member
          WHERE m.kind='season' GROUP BY m.node,m.member
        ), policy_child_flags AS (
          SELECT node,
        """ + OrFlags("flags") + """
           flags FROM policy_episode_facts GROUP BY node
        ), policy_decisions AS MATERIALIZED (
          SELECT f.*,f.aggregate_flags|coalesce(c.flags,0) own_flags FROM policy_facts f LEFT JOIN policy_child_flags c ON c.node=f.id
        ), policy_rows AS (
          SELECT n.*,coalesce(root.own_flags,0) root_flags,
            CASE WHEN n.level=2 THEN coalesce(parent.own_flags,0) ELSE 0 END parent_flags
          FROM policy_decisions n
        """ + " LEFT JOIN " + ancestors + " root ON root.id=n.root LEFT JOIN " + ancestors + " parent ON parent.id=n.parent)";
    }

    internal static string Visible(string alias) =>
        $"{alias}.safety_flags=0 AND ({alias}.own_flags & ~{UnknownMask})=0 AND ({alias}.root_flags & ~{UnknownMask})=0 AND ({alias}.parent_flags & ~{UnknownMask})=0";

    internal static async Task<Dictionary<string, CleanupEligibility>> ReadAsync(SqliteConnection connection, SqliteTransaction transaction,
        TvScopeRow[] rows, CleanupPolicy? policy, DateTimeOffset now, CancellationToken ct)
    {
        if (policy is null || rows.Length == 0)
        {
            return rows.ToDictionary(row => row.Key, _ => new CleanupEligibility());
        }
        Configure(connection, policy, now);
        var contexts = await ReportingTvScopeMetadata.ContextAsync(connection, transaction, rows, ct).ConfigureAwait(false);
        await using var command = ReportingDb.Command(connection, transaction,
            "WITH " + Cte + " SELECT id,own_flags,safety_flags FROM policy_rows WHERE id IN (SELECT value FROM json_each($keys))",
            ("$libraries", JsonSerializer.Serialize(policy.LibraryIds)), ("$keys", JsonSerializer.Serialize(contexts.Keys)),
            ("$policyRoots", JsonSerializer.Serialize(rows.Select(row => row.Root).Distinct())));
        var flags = new Dictionary<string, CleanupPolicyFailure>();
        var safeguards = new Dictionary<string, long>();
        await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                flags[reader.GetString(0)] = (CleanupPolicyFailure)reader.GetInt64(1);
                safeguards[reader.GetString(0)] = reader.GetInt64(2);
            }
        }
        return Eligibility(rows, contexts, flags, safeguards);
    }

    internal static async Task<Dictionary<string, CleanupEligibility>> ReadPreparedAsync(SqliteConnection connection,
        SqliteTransaction transaction, TvScopeRow[] rows, IReadOnlyDictionary<string, TvScopeRow> contexts, CancellationToken ct)
    {
        await using var command = ReportingDb.Command(connection, transaction,
            "SELECT id,own_flags,safety_flags FROM " + PreparedCleanupReadiness.Table +
            " WHERE id IN (SELECT value FROM json_each($keys))", ("$keys", JsonSerializer.Serialize(contexts.Keys)));
        var flags = new Dictionary<string, CleanupPolicyFailure>();
        var safeguards = new Dictionary<string, long>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            flags[reader.GetString(0)] = (CleanupPolicyFailure)reader.GetInt64(1);
            safeguards[reader.GetString(0)] = reader.GetInt64(2);
        }
        return Eligibility(rows, contexts, flags, safeguards);
    }

    private static Dictionary<string, CleanupEligibility> Eligibility(TvScopeRow[] rows,
        IReadOnlyDictionary<string, TvScopeRow> contexts, Dictionary<string, CleanupPolicyFailure> flags, Dictionary<string, long> safeguards)
    {
        CleanupPolicyIssue[] Reasons(string key) => CleanupPolicyRules.Reasons(flags.GetValueOrDefault(key), key)
            .Select(reason => contexts.TryGetValue(key, out var context) ? reason with { Kind = context.Kind, Title = context.Item.Title } : reason).ToArray();
        return rows.ToDictionary(row => row.Key, row =>
        {
            var ancestorKeys = row.Key == row.Root ? [] : new[] { row.Root, row.Parent }.OfType<string>().Where(key => key != row.Key).Distinct().ToArray();
            var ancestorFlags = ancestorKeys.Aggregate(CleanupPolicyFailure.None, (value, key) => value | flags.GetValueOrDefault(key));
            return new CleanupEligibility
            {
                BlockingReasons = BlockingReasons(safeguards[row.Key]),
                PolicyEligible = CleanupPolicyRules.Eligible(flags[row.Key]),
                OwnReasons = Reasons(row.Key),
                AncestorPolicyEligible = CleanupPolicyRules.Eligible(ancestorFlags),
                AncestorReasons = ancestorKeys.SelectMany(Reasons).ToArray()
            };
        });
    }

    private static string[] BlockingReasons(long flags)
    {
        var reasons = new List<string>();
        if ((flags & 1) != 0)
        {
            reasons.Add("Protected by an active preservation rule");
        }
        if ((flags & 2) != 0)
        {
            reasons.Add("Pending keep request");
        }
        if ((flags & 4) != 0)
        {
            reasons.Add("A prior deletion outcome is uncertain; verify and resolve it before planning this title again");
        }
        if ((flags & 8) != 0)
        {
            reasons.Add("Deletion is disabled on a source media server");
        }
        if ((flags & 16) != 0)
        {
            reasons.Add("This scope already belongs to an active cleanup plan.");
        }
        if ((flags & 32) != 0)
        {
            reasons.Add("Existing plan ownership is still being indexed.");
        }
        return [.. reasons];
    }

    private static string OrFlags(string column) => string.Join(" | ", Enum.GetValues<CleanupPolicyFailure>()
        .Where(flag => flag != 0).Select(flag => "coalesce(max(" + column + " & " + (long)flag + "),0)"));

    private static DateTimeOffset? Date(double? value) => value is > 0 and < 5373485 ?
        DateTimeOffset.UnixEpoch.AddDays(value.Value - 2440587.5) : null;
}
