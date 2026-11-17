namespace DavidHome.Lensarr.Models;

/// <summary>The truthful all-verified result of one bounded atomic recipient submission.</summary>
/// <param name="Items">One result for every deduplicated submitted position.</param>
/// <param name="RequestedCount">The number of exact submitted positions.</param>
/// <param name="CreatedCount">New durable pending requests.</param>
/// <param name="UnchangedCount">Existing requests whose state and reason were preserved.</param>
public sealed record PublicKeepBulkResult(PublicKeepBulkItem[] Items, int RequestedCount, int CreatedCount, int UnchangedCount);
