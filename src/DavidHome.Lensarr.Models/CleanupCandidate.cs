namespace DavidHome.Lensarr.Models;

/// <summary>A title&apos;s current cleanup eligibility and the reasons for its evaluation.</summary>
/// <param name="Metrics">The title statistics used in this cleanup evaluation.</param>
/// <param name="Eligible">Whether all criteria and independent deletion safety checks pass.</param>
/// <param name="Reasons">Human-readable eligibility, blocking or preservation reasons.</param>
public record CleanupCandidate(
    TitleMetrics Metrics,
    bool Eligible,
    string[] Reasons)
{
    /// <summary>One owning plan and total owner count, or truthful initial indexing status.</summary>
    public CleanupPlanConflict? ActivePlan { get; init; }
    /// <summary>Informational history limitations that do not prevent reviewing or deleting an otherwise eligible title.</summary>
    public string[] Warnings { get; init; } = [];
    /// <summary>Own and inherited policy decisions, separate from independent inventory and operation checks.</summary>
    public CleanupEligibility Eligibility { get; init; } = new();
}
