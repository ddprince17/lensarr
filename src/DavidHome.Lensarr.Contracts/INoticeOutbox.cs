using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Contracts;

/// <summary>Bounded indexed notice outbox reads, independent of playback and media inventory.</summary>
public interface INoticeOutbox
{
    /// <summary>Reads at most the requested number of due, unclaimed notices, oldest first.</summary>
    /// <param name="now">The authoritative dispatcher clock.</param>
    /// <param name="limit">A bounded batch size between one and one hundred.</param>
    /// <param name="ct">Host shutdown or caller cancellation.</param>
    /// <returns>Due queued, deferred or temporarily paused notices; Sending is never returned.</returns>
    Task<ReportDelivery[]> DueAsync(DateTimeOffset now, int limit, CancellationToken ct);

    /// <summary>Claims one unchanged due delivery only while its current lease, plan, recipient and capability remain valid.</summary>
    /// <param name="expected">The exact indexed outbox snapshot, including its immutable mail.</param>
    /// <param name="owner">The current durable SMTP lease owner.</param>
    /// <param name="now">The authoritative claim time.</param>
    /// <param name="maximumAttempts">The validated total-attempt bound.</param>
    /// <param name="ct">Host shutdown or caller cancellation.</param>
    /// <returns>The atomically persisted Sending claim, or null when any precondition changed.</returns>
    Task<ReportDelivery?> TryClaimAsync(ReportDelivery expected, string owner, DateTimeOffset now, int maximumAttempts, CancellationToken ct);

    /// <summary>Atomically records one outcome and audit only for its still-Sending durable claim, preserving immutable mail.</summary>
    /// <param name="outcome">The safe outcome metadata, not a replacement recipient or mail envelope.</param>
    /// <param name="owner">The original delivery claim.</param>
    /// <param name="now">The authoritative outcome time.</param>
    /// <param name="ct">Durable outcome persistence cancellation.</param>
    /// <returns>Whether the matching claim was finalized.</returns>
    Task<bool> CompleteClaimAsync(ReportDelivery outcome, string owner, DateTimeOffset now, CancellationToken ct);

    /// <summary>Records a no-send state only if the exact due snapshot and global lease are still current.</summary>
    /// <param name="expected">The immutable due snapshot that was validated.</param>
    /// <param name="outcome">Safe cancelled, failed, paused or unknown-history metadata.</param>
    /// <param name="owner">The current global SMTP-only lease owner.</param>
    /// <param name="now">The authoritative decision time.</param>
    /// <param name="ct">Caller cancellation.</param>
    /// <returns>Whether the unchanged unclaimed state was updated.</returns>
    Task<bool> UpdateUnclaimedAsync(ReportDelivery expected, ReportDelivery outcome, string owner, DateTimeOffset now, CancellationToken ct);

    /// <summary>Marks at most one hundred abandoned Sending claims uncertain without making them retryable.</summary>
    /// <param name="now">The authoritative recovery clock.</param>
    /// <param name="ct">Host startup or dispatcher cancellation.</param>
    /// <returns>The number of conservatively recovered claims.</returns>
    Task<int> RecoverExpiredAsync(DateTimeOffset now, CancellationToken ct);

    /// <summary>Pages plans with at least one acceptance and all required captured recipients accepted or explicitly excluded.</summary>
    /// <param name="afterId">The previous candidate key, or null to start the next bounded pass.</param>
    /// <param name="limit">A batch size between one and one hundred.</param>
    /// <param name="ct">Caller cancellation.</param>
    /// <returns>Coarse completion candidates; canonical privacy, exclusions and cancellation must still be verified.</returns>
    Task<NoticeCompletionCandidate[]> CompletionCandidatesAsync(string? afterId, int limit, CancellationToken ct);
}
