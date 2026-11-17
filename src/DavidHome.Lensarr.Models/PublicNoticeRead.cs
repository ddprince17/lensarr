namespace DavidHome.Lensarr.Models;

/// <summary>A bounded snapshot page and its same-transaction canonical authorization evidence.</summary>
/// <param name="Access">The canonical binding evidence.</param>
/// <param name="Items">The bounded frozen entries.</param>
/// <param name="Matches">The exact global search count.</param>
/// <param name="HasMore">Whether a continuation exists.</param>
/// <param name="InventoryVerified">Whether every displayed frozen source/copy identity remains entitled and verified.</param>
public sealed record PublicNoticeRead(PublicNoticeAccess Access, PublicNoticeItem[] Items, int Matches, bool HasMore, bool InventoryVerified)
{
    /// <summary>Only this grant's recipient request states for the returned frozen positions.</summary>
    public Dictionary<int, string> KeepStates { get; init; } = [];
    /// <summary>The exact section-filter count before applying the global search or pagination.</summary>
    public int FilterTotal { get; init; }
}
