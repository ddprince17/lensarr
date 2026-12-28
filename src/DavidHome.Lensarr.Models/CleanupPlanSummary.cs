namespace DavidHome.Lensarr.Models;

/// <summary>Administrator plan header with aggregate frozen outcomes and no target array payload.</summary>
public record CleanupPlanSummary : CleanupBatch
{
    /// <summary>Total frozen titles, independent of the displayed page or search.</summary>
    public int TargetCount { get; init; }
    /// <summary>The reviewed title when the entire plan covers just one item.</summary>
    public string? SingleTargetTitle { get; init; }
    /// <summary>The recorded reason a completed single-title plan was skipped, failed or needs verification.</summary>
    public string? SingleTargetIssue { get; init; }
    /// <summary>Sum of known frozen physical sizes, matching existing plan totals.</summary>
    public long TotalEstimatedBytes { get; init; }
    /// <summary>Whether any frozen action was started.</summary>
    public bool HasAttemptedActions { get; init; }
    /// <summary>Whether a frozen target needs independent verification.</summary>
    public bool HasUncertainTargets { get; init; }
    /// <summary>Whether a frozen target failed.</summary>
    public bool HasFailedTargets { get; init; }
    /// <summary>Number of titles with at least one confirmed file-deletion outcome.</summary>
    public int DeletedTargetCount { get; init; }
    /// <summary>Number of titles with at least one confirmed media or monitoring change.</summary>
    public int ChangedTargetCount { get; init; }
    /// <summary>Number of targets whose reviewed operations all completed.</summary>
    public int CompletedTargetCount { get; init; }
    /// <summary>Number of skipped frozen targets.</summary>
    public int SkippedTargetCount { get; init; }
    /// <summary>Number of failed frozen targets.</summary>
    public int FailedTargetCount { get; init; }
    /// <summary>Number of targets requiring independent outcome verification.</summary>
    public int UncertainTargetCount { get; init; }
    /// <summary>Number of provider-confirmed monitoring changes across all frozen records.</summary>
    public int MonitoringSucceededCount { get; init; }
    /// <summary>Persisted record version binding expanded pages to their displayed header.</summary>
    public string RecordsVersion { get; init; } = "";
}
