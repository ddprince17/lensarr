using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Validates presentation-only filters without changing recipient or content authority.</summary>
public static class NoticeFilters
{
    /// <summary>Accepts only the three explicit public filter names.</summary>
    /// <param name="filter">The optional untrusted query value.</param>
    /// <returns>The validated captured-section filter.</returns>
    public static NoticeItemFilter Parse(string? filter) => filter switch
    {
        null or "" or "all" => NoticeItemFilter.All,
        "related" => NoticeItemFilter.Related,
        "other" => NoticeItemFilter.Other,
        _ => throw new ReportingException("Choose All, Related to my requests, or Other planned items.")
    };
}
