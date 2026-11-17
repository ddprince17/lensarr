namespace DavidHome.Lensarr.Models;

/// <summary>A bounded public page containing only the capability's recipient snapshot.</summary>
/// <param name="PlanName">The captured plan label.</param>
/// <param name="Total">The full captured authorized item count.</param>
/// <param name="Matches">The exact global search count.</param>
/// <param name="Start">The one-based displayed range start, or zero for no matches.</param>
/// <param name="Items">The bounded authorized page.</param>
/// <param name="ExpiresAt">The captured waiting deadline, or null before the wait begins.</param>
/// <param name="ServerTime">The authoritative response time used to clear an open page at its deadline.</param>
/// <param name="NextCursor">Protected continuation state, or null at the end.</param>
public sealed record PublicNoticePage(string PlanName, int Total, int Matches, int Start, PublicNoticeEntry[] Items, string? NextCursor, DateTimeOffset? ExpiresAt, DateTimeOffset ServerTime)
{
    /// <summary>Whether the newly issued notice supports a separately authorized keep request.</summary>
    public bool KeepRequestsSupported { get; init; }
    /// <summary>Whether the current request supplied that independent write proof.</summary>
    public bool CanRequestKeep { get; init; }
    /// <summary>The exact section-filter count before applying the global search or pagination.</summary>
    public int FilterTotal { get; init; }
}
