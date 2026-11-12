using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Applies captured series/season policy without inheriting unrelated operation-proof failures.</summary>
public static class CleanupAncestorPolicies
{
    /// <summary>Combines own action assessment with structured ancestor policy facts.</summary>
    /// <param name="candidate">The independently assessed selected scope.</param>
    /// <param name="ancestors">All applicable parent policy decisions.</param>
    /// <returns>A blocked candidate only when an ancestor has a known policy failure.</returns>
    public static CleanupCandidate Apply(CleanupCandidate candidate, IEnumerable<CleanupEligibility> ancestors)
    {
        var decisions = ancestors.ToArray();
        bool? state = decisions.Any(decision => decision.PolicyEligible == false) ? false :
            decisions.Any(decision => decision.PolicyEligible is null) ? null : true;
        var reasons = decisions.SelectMany(decision => decision.OwnReasons).Distinct().ToArray();
        var blocked = reasons.Where(reason => CleanupPolicyRules.Eligible(reason.Code) == false)
            .Select(reason => "Excluded by ancestor cleanup policy (" + reason.ScopeKey + "): " + reason.Message);
        return candidate with
        {
            Eligible = candidate.Eligible && state != false,
            Reasons = state == false ? [.. candidate.Reasons, .. blocked] : candidate.Reasons,
            Eligibility = candidate.Eligibility with { AncestorPolicyEligible = state, AncestorReasons = reasons }
        };
    }

    /// <summary>Evaluates meaningful ancestors from complete current membership, with no finite action limit.</summary>
    /// <param name="snapshot">The coherent all-viewer retained evidence and catalog.</param>
    /// <param name="catalog">The current canonical catalog and source identities.</param>
    /// <param name="scope">The exact selected child scope.</param>
    /// <param name="analytics">The existing source-precedence-aware calculator.</param>
    /// <param name="settings">Playback qualification configuration.</param>
    /// <param name="policy">Captured criteria and exact library filters.</param>
    /// <param name="now">The evaluation instant.</param>
    /// <param name="cache">Request-local parent decisions shared by multiple selections.</param>
    /// <returns>Series and, for an episode, meaningful complete-season policy decisions.</returns>
    public static CleanupEligibility[] Evaluate(LibrarySnapshot snapshot, CatalogSnapshot catalog, CatalogTitle scope,
        AnalyticsService analytics, AppSettings settings, CleanupPolicy policy, DateTimeOffset now, Dictionary<string, CleanupEligibility> cache)
    {
        if (scope.ScopeKind == CleanupScopeKind.WholeTitle)
        {
            return [];
        }
        var rootKey = scope.ParentTitleKey!;
        var root = CleanupScopes.Resolve(catalog, rootKey, policy.LibraryIds);
        CleanupEligibility Decision(CatalogTitle item)
        {
            if (!cache.TryGetValue(item.Key, out var decision))
            {
                var metric = analytics.Titles(CleanupScopes.ForMetrics(snapshot, item), settings, now).Single();
                decision = Own(snapshot, item, metric, analytics, settings, policy, now);
                cache.Add(item.Key, decision);
            }
            return decision;
        }
        var ancestors = new List<CleanupEligibility> { Decision(root) };
        if (scope.ScopeKind == CleanupScopeKind.Episode && scope.SeasonNumber is { } season)
        {
            var members = root.Leaves.Where(leaf => leaf.SeasonNumber == season).ToArray();
            if (members.Length > 0)
            {
                var parent = CleanupScopes.Build(root, root.Sources, members, snapshot.Connections, CleanupScopeKind.Season, season, null);
                ancestors.Add(Decision(parent));
            }
        }
        return [.. ancestors];
    }

    internal static CleanupEligibility Own(LibrarySnapshot snapshot, CatalogTitle item, TitleMetrics metric,
        AnalyticsService analytics, AppSettings settings, CleanupPolicy policy, DateTimeOffset now)
    {
        var decision = CleanupPolicyRules.Evaluate(metric, policy, now);
        if (item.ScopeKind != CleanupScopeKind.Season)
        {
            return decision;
        }
        var root = snapshot.Titles.Single(title => title.Key == item.ParentTitleKey);
        var issues = new List<CleanupPolicyIssue>(decision.OwnReasons);
        var assets = new TitleAssetIdentity(root.Key, root.Leaves, snapshot.Connections.ToDictionary(connection => connection.Id));
        var children = item.Leaves.GroupBy(leaf => leaf.SeasonNumber is >= 0 && leaf.EpisodeNumber is > 0 ?
            leaf.SeasonNumber + ":" + leaf.EpisodeNumber : leaf.Id).Select(member =>
            {
                var source = member.First();
                var files = member.SelectMany(leaf => leaf.Files.Select(file => (Asset: assets.Key(leaf, file, out _), file.SizeBytes)))
                    .GroupBy(file => file.Asset).ToArray();
                return root with
                {
                    Key = item.Key + "~policy-member~" + source.Id,
                    ScopeKind = CleanupScopeKind.Episode,
                    ParentTitleKey = root.Key,
                    Sources = member.ToArray(),
                    Leaves = member.ToArray(),
                    ParentSources = item.ParentSources,
                    LatestAddedAt = member.Max(leaf => leaf.SourceAddedAt ?? leaf.FirstObservedAt),
                    LibraryIds = member.Select(leaf => leaf.ConnectionId + ":" + leaf.LibraryId).Distinct().ToArray(),
                    EstimatedBytes = files.Length == 0 || files.Any(group => group.All(file => file.SizeBytes is null)) ? null :
                        files.Sum(group => group.Max(file => file.SizeBytes ?? 0))
                };
            }).ToArray();
        // Evaluate all exact member identities in one evidence pass. Display numbering never links history.
        var memberSnapshot = snapshot with
        {
            Titles = children,
            Identities = children.Select(child => new ContentIdentity
            {
                Id = child.Key,
                Kind = child.Kind,
                SourceItemIds = child.Sources.Select(source => source.Id).ToArray()
            }).ToArray()
        };
        foreach (var childMetric in analytics.Titles(memberSnapshot, settings, now))
        {
            issues.AddRange(CleanupPolicyRules.Evaluate(childMetric, policy, now).OwnReasons.Select(reason =>
                reason with { ScopeKey = item.Key, Kind = "season", Title = item.Title }));
        }
        var reasons = issues.Distinct().ToArray();
        var flags = reasons.Aggregate(CleanupPolicyFailure.None, (value, reason) => value | reason.Code);
        return decision with { PolicyEligible = CleanupPolicyRules.Eligible(flags), OwnReasons = reasons };
    }
}
