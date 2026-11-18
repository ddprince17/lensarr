using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Contracts;

/// <summary>Dedicated durable cleanup preparation coordination with short indexed transactions.</summary>
public interface ICleanupReviewStore
{
    /// <summary>Requests or deduplicates one explicit preparation; never performs provider or catalog work.</summary>
    /// <param name="batchId">The exact plan.</param>
    /// <param name="expectedRevision">The administrator's displayed revision.</param>
    /// <param name="lastSeenGeneration">The displayed generation, if any.</param>
    /// <param name="refresh">Whether this explicitly requests refreshed checks.</param>
    /// <param name="now">The authoritative clock.</param>
    /// <param name="ct">Caller cancellation.</param>
    /// <returns>The authoritative current status.</returns>
    Task<CleanupReviewStatus> RequestAsync(string batchId, int expectedRevision, long? lastSeenGeneration, bool refresh, DateTimeOffset now, CancellationToken ct);

    /// <summary>Reads only current plan and result metadata; never reads result rows or files.</summary>
    /// <param name="batchId">The exact plan.</param>
    /// <param name="now">The authoritative clock.</param>
    /// <param name="ct">Caller cancellation.</param>
    /// <returns>The current status, including stale previous display metadata.</returns>
    Task<CleanupReviewStatus> StatusAsync(string batchId, DateTimeOffset now, CancellationToken ct);

    /// <summary>Atomically claims one due generation or expired worker lease.</summary>
    /// <param name="owner">The unique worker claim.</param>
    /// <param name="now">The authoritative clock.</param>
    /// <param name="leaseUntil">The bounded exclusive lease expiry.</param>
    /// <param name="ct">Worker cancellation.</param>
    /// <returns>One durable claim, or null when no eligible work remains.</returns>
    Task<CleanupReviewJob?> TryClaimAsync(string owner, DateTimeOffset now, DateTimeOffset leaseUntil, CancellationToken ct);

    /// <summary>Renews only the unchanged live generation and owner.</summary>
    /// <param name="job">The exact claim.</param>
    /// <param name="now">The authoritative clock.</param>
    /// <param name="leaseUntil">The new bounded exclusive lease expiry.</param>
    /// <param name="ct">Worker cancellation.</param>
    /// <returns>False when cancellation, revision, replacement or expiry removed ownership.</returns>
    Task<bool> RenewAsync(CleanupReviewJob job, DateTimeOffset now, DateTimeOffset leaseUntil, CancellationToken ct);
}
