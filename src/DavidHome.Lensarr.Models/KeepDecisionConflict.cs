namespace DavidHome.Lensarr.Models;

/// <summary>Safe selection routing without provider details or confirmation of missing request identities.</summary>
/// <param name="Reason">A stable conflict reason.</param>
/// <param name="AffectedIds">Only caller-submitted keys, or the complete submitted selection for unavailable identities.</param>
public sealed record KeepDecisionConflict(string Reason, string[] AffectedIds);
