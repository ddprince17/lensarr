namespace DavidHome.Lensarr.Models;

/// <summary>Dedicated cleanup review preparation metadata; never provider execution authorization.</summary>
/// <param name="BatchId">The exact plan.</param>
/// <param name="BatchRevision">The current canonical revision.</param>
/// <param name="RequestedGeneration">The latest requested generation.</param>
/// <param name="CompletedGeneration">The latest completed immutable snapshot, including stale display data.</param>
/// <param name="Status">Scheduled, queued, running, provisional, current, stale, failed or cancelled.</param>
/// <param name="Phase">The safe current operation phase.</param>
/// <param name="EligibleAt">When queued preparation is due.</param>
/// <param name="CheckedAt">When the displayed snapshot was checked.</param>
/// <param name="ExpiresAt">The displayed snapshot expiry.</param>
/// <param name="WaitRemainingSeconds">Remaining captured waiting time, never an extended deadline.</param>
/// <param name="Stale">Whether displayed evidence is unavailable or no longer authoritative.</param>
/// <param name="CanConfirm">True only for current, unconsumed, unexpired post-wait evidence.</param>
/// <param name="TotalCount">Every frozen target, including retained and missing targets.</param>
/// <param name="EligibleCount">Eligible targets across the complete immutable snapshot.</param>
/// <param name="ReviewId">The latest completed snapshot identifier for display and explicit confirmation.</param>
public sealed record CleanupReviewStatus(string BatchId, int BatchRevision, long RequestedGeneration, long? CompletedGeneration, string Status, string Phase, DateTimeOffset? EligibleAt, DateTimeOffset? CheckedAt, DateTimeOffset? ExpiresAt, double WaitRemainingSeconds, bool Stale, bool CanConfirm, int TotalCount, int EligibleCount, string? ReviewId);
