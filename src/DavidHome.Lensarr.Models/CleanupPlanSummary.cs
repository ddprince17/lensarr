namespace DavidHome.Lensarr.Models;

/// <summary>Administrator plan header with aggregate frozen outcomes and no target array payload.</summary>
public record CleanupPlanSummary : CleanupBatch
{
    /// <summary>Total frozen titles, independent of the displayed page or search.</summary>
    public int TargetCount { get; init; }
    /// <summary>Sum of known frozen physical sizes, matching existing plan totals.</summary>
    public long TotalEstimatedBytes { get; init; }
    /// <summary>Whether any frozen action was started.</summary>
    public bool HasAttemptedActions { get; init; }
    /// <summary>Whether a frozen target needs independent verification.</summary>
    public bool HasUncertainTargets { get; init; }
    /// <summary>Whether a frozen target failed.</summary>
    public bool HasFailedTargets { get; init; }
    /// <summary>Persisted record version binding expanded pages to their displayed header.</summary>
    public string RecordsVersion { get; init; } = "";
}
