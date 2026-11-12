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
                decision = CleanupPolicyRules.Evaluate(metric, policy, now);
                if (item.ScopeKind == CleanupScopeKind.Season)
                {
                    var issues = new List<CleanupPolicyIssue>(decision.OwnReasons);
                    foreach (var member in item.Leaves.GroupBy(leaf => leaf.SeasonNumber is >= 0 && leaf.EpisodeNumber is > 0 ?
                        leaf.SeasonNumber + ":" + leaf.EpisodeNumber : leaf.Id))
                    {
                        var source = member.First();
                        var child = CleanupScopes.Build(root, root.Sources, member.ToArray(), snapshot.Connections,
                            CleanupScopeKind.Episode, source.SeasonNumber ?? 0, source.EpisodeNumber ?? 1) with
                        {
                            Key = item.Key + "~policy-member~" + source.Id
                        };
                        var childMetric = analytics.Titles(CleanupScopes.ForMetrics(snapshot, child), settings, now).Single();
                        issues.AddRange(CleanupPolicyRules.Evaluate(childMetric, policy, now).OwnReasons.Select(reason =>
                            reason with { ScopeKey = item.Key, Kind = "season", Title = item.Title }));
                    }
                    var reasons = issues.Distinct().ToArray();
                    var flags = reasons.Aggregate(CleanupPolicyFailure.None, (value, reason) => value | reason.Code);
                    decision = decision with { PolicyEligible = CleanupPolicyRules.Eligible(flags), OwnReasons = reasons };
                }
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
}
