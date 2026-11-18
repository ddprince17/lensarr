using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Contracts;

/// <summary>Transactional keep mutations and bounded authorized decision listings.</summary>
public interface IKeepRequestStore
{
    /// <summary>Verifies all exact positions and current authority, then atomically creates only absent pending requests.</summary>
    /// <param name="grantId">The read bearer hash, not the bearer itself.</param>
    /// <param name="proof">The separate memory-only write proof; never persisted, logged or used as an SQL parameter.</param>
    /// <param name="positions">The deduplicated bounded frozen positions.</param>
    /// <param name="reason">The normalized optional common reason.</param>
    /// <param name="bulk">Whether to use a bulk summary audit rather than the single-request action.</param>
    /// <param name="ct">Caller cancellation.</param>
    /// <returns>All per-position outcomes or a generic failure with no partial writes.</returns>
    Task<PublicKeepBulkResult> SubmitAsync(string grantId, string proof, int[] positions, string reason, bool bulk, CancellationToken ct);

    /// <summary>Atomically applies one optimistic admin answer and only its verifiably owned protection.</summary>
    /// <param name="id">The server-resolved request.</param>
    /// <param name="batchId">The request's server-resolved plan, checked again in the transaction.</param>
    /// <param name="command">The expected versions and authenticated audit identity.</param>
    /// <param name="ct">Caller cancellation.</param>
    /// <returns>The committed current row; stale or unsafe changes fail without partial writes.</returns>
    Task<KeepRequestRow> DecideAsync(string id, string batchId, KeepDecisionCommand command, CancellationToken ct);

    /// <summary>Atomically answers a bounded pending selection after rechecking every canonical expectation and scope.</summary>
    /// <param name="items">The complete explicit selection.</param>
    /// <param name="resolvedPlans">Server-resolved request-to-plan bindings whose coordinators are held.</param>
    /// <param name="decision">The shared accepted or declined answer.</param>
    /// <param name="actor">Authenticated administrator identity, never from JSON.</param>
    /// <param name="ct">Caller cancellation.</param>
    /// <returns>Only selected committed rows; any stale or ineligible item rejects the complete transaction.</returns>
    Task<KeepBulkDecisionResult> DecideBulkAsync(KeepDecisionSelection[] items, IReadOnlyDictionary<string, string> resolvedPlans,
        string decision, string actor, CancellationToken ct);

    /// <summary>Reads one keyset page with batched name, frozen-title and decision-eligibility metadata.</summary>
    /// <param name="request">The bounded listing request.</param>
    /// <param name="personId">The authenticated viewer's person, or null only for administrators.</param>
    /// <param name="administrator">Whether administrator-only action and audit metadata may be returned.</param>
    /// <param name="ct">Caller cancellation.</param>
    /// <returns>The current page without per-row follow-up queries or history replay.</returns>
    Task<CursorPage<KeepRequestRow>> ListAsync(ListingRequest request, string? personId, bool administrator, CancellationToken ct);
}
