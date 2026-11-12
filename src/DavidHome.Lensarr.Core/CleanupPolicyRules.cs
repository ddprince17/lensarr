using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Shares allocation-free policy predicates between indexed discovery and authoritative cleanup admission.</summary>
public static class CleanupPolicyRules
{
    private const CleanupPolicyFailure Unknown = CleanupPolicyFailure.PlaybackDateUnknown | CleanupPolicyFailure.SizeUnknown;

    /// <summary>Extracts policy facts without treating missing operation proof as a policy failure.</summary>
    /// <param name="metric">All-viewer, all-time statistics for the exact source/library scope.</param>
    /// <param name="policy">The captured cleanup criteria.</param>
    /// <returns>Compact policy facts.</returns>
    public static CleanupPolicyFacts Facts(TitleMetrics metric, CleanupPolicy policy) => new(metric.Item.Kind, metric.Item.LatestAddedAt,
        metric.LastPlayedAt, metric.RecordedPlays, metric.ProviderPlayCount, metric.HasResumePosition, metric.Item.EstimatedBytes,
        policy.LibraryIds.Length == 0 || metric.Item.LibraryIds.Intersect(policy.LibraryIds).Any());

    /// <summary>Evaluates captured policy criteria without inspecting certification, providers or mutable workflow state.</summary>
    /// <param name="facts">Compact facts from exact retained membership.</param>
    /// <param name="policy">The captured cleanup criteria.</param>
    /// <param name="now">The evaluation instant.</param>
    /// <returns>Stable known-failure and missing-fact flags.</returns>
    public static CleanupPolicyFailure Failures(CleanupPolicyFacts facts, CleanupPolicy policy, DateTimeOffset now)
    {
        var failures = CleanupPolicyFailure.None;
        if (!policy.Kinds.Contains(facts.Kind))
        {
            failures |= CleanupPolicyFailure.KindExcluded;
        }
        if (!facts.LibraryIncluded)
        {
            failures |= CleanupPolicyFailure.LibraryExcluded;
        }
        if (facts.AddedAt > now.AddDays(-policy.MinimumAgeDays))
        {
            failures |= CleanupPolicyFailure.AddedRecently;
        }
        if (facts.LastPlayedAt is { } last)
        {
            if (last > now.AddDays(-policy.InactiveDays))
            {
                failures |= CleanupPolicyFailure.PlayedRecently;
            }
        }
        else if (facts.RecordedPlays > 0 || facts.ProviderPlayCount > 0)
        {
            failures |= CleanupPolicyFailure.PlaybackDateUnknown;
        }
        else
        {
            if (!policy.IncludeNeverPlayed)
            {
                failures |= CleanupPolicyFailure.NeverPlayedExcluded;
            }
            if (facts.AddedAt > now.AddDays(-policy.NeverPlayedAgeDays))
            {
                failures |= CleanupPolicyFailure.NeverPlayedTooNew;
            }
        }
        if (facts.HasResumePosition)
        {
            failures |= CleanupPolicyFailure.ResumePosition;
        }
        if (policy.MaximumPlays is { } maximum && Math.Max(facts.RecordedPlays, facts.ProviderPlayCount ?? 0) > maximum)
        {
            failures |= CleanupPolicyFailure.PlayCountExceeded;
        }
        if (policy.MinimumSizeBytes is { } minimum)
        {
            if (facts.EstimatedBytes is null)
            {
                failures |= CleanupPolicyFailure.SizeUnknown;
            }
            else if (facts.EstimatedBytes < minimum)
            {
                failures |= CleanupPolicyFailure.SizeBelowMinimum;
            }
        }
        return failures;
    }

    /// <summary>Distinguishes known policy failure from missing facts without interpreting human-readable reasons.</summary>
    /// <param name="failures">Structured policy flags.</param>
    /// <returns>The evaluated policy state.</returns>
    public static bool? Eligible(CleanupPolicyFailure failures) => (failures & ~Unknown) != 0 ? false : failures == 0 ? true : null;

    /// <summary>Returns structured reasons for the scope that supplied each policy fact.</summary>
    /// <param name="failures">Structured known failures and missing facts.</param>
    /// <param name="scopeKey">The canonical scope identity.</param>
    /// <returns>User-facing reasons with stable criterion codes.</returns>
    public static CleanupPolicyIssue[] Reasons(CleanupPolicyFailure failures, string scopeKey) =>
        [.. Enum.GetValues<CleanupPolicyFailure>().Where(code => code != 0 && (failures & code) != 0)
            .Select(code => new CleanupPolicyIssue(code, Message(code), scopeKey))];

    /// <summary>Evaluates policy-only eligibility for exact metrics, independently of action proof.</summary>
    /// <param name="metric">The scope's all-viewer, all-time statistics.</param>
    /// <param name="policy">The captured criteria.</param>
    /// <param name="now">The evaluation instant.</param>
    /// <returns>Own policy decision; ancestors are populated by the scope evaluator.</returns>
    public static CleanupEligibility Evaluate(TitleMetrics metric, CleanupPolicy policy, DateTimeOffset now)
    {
        var failures = Failures(Facts(metric, policy), policy, now);
        var kind = metric.Item.ScopeKind switch
        {
            CleanupScopeKind.Season => "season",
            CleanupScopeKind.Episode => "episode",
            _ => metric.Item.Kind == MediaKind.Movie ? "movie" : "series"
        };
        return new()
        {
            PolicyEligible = Eligible(failures),
            OwnReasons = Reasons(failures, metric.Item.Key).Select(reason => reason with { Kind = kind, Title = metric.Item.Title }).ToArray(),
            AncestorPolicyEligible = true
        };
    }

    private static string Message(CleanupPolicyFailure code) => code switch
    {
        CleanupPolicyFailure.KindExcluded => "This media kind is excluded by the captured policy.",
        CleanupPolicyFailure.LibraryExcluded => "This source library is excluded by the captured policy.",
        CleanupPolicyFailure.AddedRecently => "Item or episode was added recently",
        CleanupPolicyFailure.PlayedRecently => "Played within the inactivity window",
        CleanupPolicyFailure.NeverPlayedExcluded => "Never-played items are excluded by this policy",
        CleanupPolicyFailure.NeverPlayedTooNew => "Never-played item is too new",
        CleanupPolicyFailure.PlaybackDateUnknown => "Recorded plays have no reliable last-played timestamp",
        CleanupPolicyFailure.ResumePosition => "A viewer has an unfinished playback position",
        CleanupPolicyFailure.PlayCountExceeded => "Play count exceeds the policy maximum",
        CleanupPolicyFailure.SizeUnknown => "Size is unknown or below the policy minimum",
        CleanupPolicyFailure.SizeBelowMinimum => "Size is unknown or below the policy minimum",
        _ => throw new ArgumentOutOfRangeException(nameof(code))
    };
}
