using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Bounds reused checks by the same alternative-grant and source-health rules used during cleanup.</summary>
public static class CleanupReviewFreshness
{
    /// <summary>Finds the next clock-only transition for the exact policy facts evaluated by the shared indexed predicate.</summary>
    /// <param name="facts">The actual scoped predicate inputs, including ancestor and season-child checks.</param>
    /// <param name="policy">The captured criteria.</param>
    /// <param name="now">The authoritative snapshot clock.</param>
    /// <returns>The first future transition, or the maximum time when no clock-only transition remains.</returns>
    public static DateTimeOffset PolicyUntil(CleanupPolicyFacts facts, CleanupPolicy policy, DateTimeOffset now)
    {
        var transitions = new List<DateTimeOffset> { facts.AddedAt.AddDays(policy.MinimumAgeDays) };
        if (facts.LastPlayedAt is { } last)
        {
            transitions.Add(last.AddDays(policy.InactiveDays));
        }
        else if (facts.RecordedPlays == 0 && facts.ProviderPlayCount is not > 0)
        {
            transitions.Add(facts.AddedAt.AddDays(policy.NeverPlayedAgeDays));
        }
        return transitions.Where(time => time > now).DefaultIfEmpty(DateTimeOffset.MaxValue).Min();
    }

    /// <summary>Finds the first required permission expiry without treating alternatives as cumulative obligations.</summary>
    /// <param name="person">The current canonical recipient.</param>
    /// <param name="requirements">The existing required alternative library sets; empty retains legacy all-grant rules.</param>
    /// <param name="now">The authoritative snapshot clock.</param>
    /// <returns>An exclusive expiry, or the maximum time for stable manual grants.</returns>
    public static DateTimeOffset PermissionUntil(Person person, string[][] requirements, DateTimeOffset now)
    {
        if (person.LibraryGrants is null)
        {
            return DateTimeOffset.MaxValue;
        }
        if (requirements.Length == 0)
        {
            return person.LibraryGrants.Select(grant => grant.ValidUntil ?? DateTimeOffset.MaxValue)
                .DefaultIfEmpty(DateTimeOffset.MaxValue).Min();
        }
        return requirements.Select(alternatives => person.LibraryGrants
                .Where(grant => alternatives.Contains(grant.LibraryId) && LibraryAccessRules.Allows(person, grant.LibraryId, now))
                .Select(grant => grant.ValidUntil ?? DateTimeOffset.MaxValue).DefaultIfEmpty(now).Max())
            .DefaultIfEmpty(DateTimeOffset.MaxValue).Min();
    }
}
