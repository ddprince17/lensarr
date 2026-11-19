namespace DavidHome.Lensarr.Models;

/// <summary>Administrator-only ownership link metadata, without frozen media or provider details.</summary>
/// <param name="PlanId">The existing owning plan.</param>
/// <param name="Name">Its display name.</param>
/// <param name="Revision">Its current captured revision.</param>
public sealed record CleanupPlanOwner(string PlanId, string Name, int Revision);
