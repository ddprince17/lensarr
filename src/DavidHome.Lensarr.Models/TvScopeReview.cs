namespace DavidHome.Lensarr.Models;

/// <summary>A read-only finite-scope certification requested explicitly from a displayed catalog revision.</summary>
/// <param name="Node">The complete current membership, hashes, activity and policy eligibility.</param>
/// <param name="Revision">The reporting revision verified in the same read transaction.</param>
public sealed record TvScopeReview(TvHierarchyNode Node, string Revision);
