namespace DavidHome.Lensarr.Models;

/// <summary>Bounded administrator ownership metadata without source credentials or file paths.</summary>
/// <param name="ItemKey">The exact selected canonical scope.</param>
/// <param name="OwningPlanId">One deterministic owning plan, or null while indexing.</param>
/// <param name="OwningPlanName">Its administrator display name.</param>
/// <param name="OwnerCount">Distinct active owners of this exact proposed scope.</param>
/// <param name="IndexReady">Whether the initial ownership projection is complete.</param>
public sealed record CleanupPlanConflict(string ItemKey, string? OwningPlanId, string? OwningPlanName, int OwnerCount, bool IndexReady);
