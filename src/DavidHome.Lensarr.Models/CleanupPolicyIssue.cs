namespace DavidHome.Lensarr.Models;

/// <summary>One stable policy reason associated with the exact scope where it was established.</summary>
/// <param name="Code">The machine-readable policy criterion.</param>
/// <param name="Message">The user-facing explanation of that criterion.</param>
/// <param name="ScopeKey">The canonical scope that supplied the evidence.</param>
/// <param name="Kind">The supplying movie, series, season or episode kind.</param>
/// <param name="Title">The supplying scope's human-readable label.</param>
public sealed record CleanupPolicyIssue(CleanupPolicyFailure Code, string Message, string ScopeKey, string? Kind = null, string? Title = null);
