namespace DavidHome.Lensarr.Models;

/// <summary>A versioned administrator decision with server-derived audit identity.</summary>
/// <param name="Decision">Accepted or declined.</param>
/// <param name="ExpectedVersion">The exact displayed request decision version.</param>
/// <param name="ExpectedPlanRevision">The exact displayed current plan revision.</param>
/// <param name="Reason">An explicit bounded explanation when changing a terminal answer.</param>
/// <param name="Actor">The authenticated administrator, never supplied by the request body.</param>
public sealed record KeepDecisionCommand(string Decision, int ExpectedVersion, int ExpectedPlanRevision, string? Reason, string Actor);
