using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Contracts;

/// <summary>Bounded, durable coordination for optional readiness messages; never notice acceptance or execution authority.</summary>
public interface IReadinessOutbox
{
    /// <summary>Reads at most one hundred queued optional messages using the readiness index.</summary>
    Task<CleanupReadyNotification[]> DueAsync(int limit, CancellationToken ct);
    /// <summary>Claims an unchanged queued message only with current plan, settings, recipient safety and global SMTP ownership in one transaction.</summary>
    Task<CleanupReadyNotification?> TryClaimAsync(CleanupReadyNotification expected, CleanupBatch batch, AppSettings settings, string owner, DateTimeOffset now, CancellationToken ct);
    /// <summary>Records only the matching Sending claim outcome without rewriting the plan, settings or immutable recipient.</summary>
    Task<bool> CompleteAsync(CleanupReadyNotification expected, DeliveryStatus status, string? error, string owner, DateTimeOffset now, CancellationToken ct);
    /// <summary>Retains unknown acceptance for at most one hundred abandoned claims; an active shared lease is never recovered.</summary>
    Task<int> RecoverExpiredAsync(DateTimeOffset now, CancellationToken ct);
}
