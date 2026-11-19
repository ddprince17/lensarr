using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Contracts;

/// <summary>Indexed active ownership with atomic explicit draft creation.</summary>
public interface ICleanupPlanOwnership
{
    /// <summary>Checks exact effective proposed scopes in one bounded query; never scans plan documents.</summary>
    /// <param name="scopes">Existing canonical creation scopes, including all currently selected copies.</param>
    /// <param name="ct">Caller cancellation.</param>
    /// <param name="currentPlan">The current plan only when evaluating its own existing review.</param>
    /// <returns>Only conflicts, or truthful not-ready entries for all requested scopes.</returns>
    Task<CleanupPlanConflict[]> CheckAsync(CatalogTitle[] scopes, CancellationToken ct, CleanupBatch? currentPlan = null);

    /// <summary>Commits a new draft, its ownership and creation audit atomically, or rejects the entire selection.</summary>
    /// <param name="batch">The exact newly resolved draft.</param>
    /// <param name="scopes">The canonical scopes used to construct the draft.</param>
    /// <param name="actor">Authenticated administrator identity.</param>
    /// <param name="ct">Caller cancellation.</param>
    Task CreateAsync(CleanupBatch batch, CatalogTitle[] scopes, string actor, CancellationToken ct);

    /// <summary>Resolves only selected keys and atomically verifies current proof, policy, ownership and draft persistence.</summary>
    /// <param name="draft">New unapproved header with exact selected keys; target data is constructed by the server.</param>
    /// <param name="expectedScopes">Observed inventory fingerprints; any change rejects the complete selection.</param>
    /// <param name="ct">Caller cancellation before atomic commit.</param>
    /// <returns>The fully verified persisted draft.</returns>
    Task<CleanupBatch> CreateDraftAsync(CleanupBatch draft, IReadOnlyDictionary<string, string>? expectedScopes, CancellationToken ct);

    /// <summary>Rechecks the exact draft and commits its notice state and audits in one writer transaction.</summary>
    /// <param name="draft">Original authorized draft.</param>
    /// <param name="prepared">Captured recipient, reminder and waiting decisions.</param>
    /// <param name="ct">Caller cancellation before commit.</param>
    Task CommitNoticePreparationAsync(CleanupBatch draft, CleanupBatch prepared, CancellationToken ct);

    /// <summary>Reads one revision-bound administrator owner page for an exact effective scope.</summary>
    /// <param name="itemKey">The canonical movie or TV scope.</param>
    /// <param name="request">Bounded result size and opaque continuation.</param>
    /// <param name="ct">Caller cancellation.</param>
    /// <param name="libraryIds">The existing policy library binding; empty means all current copies.</param>
    /// <returns>Only administrator plan links and revisions.</returns>
    Task<CursorPage<CleanupPlanOwner>> OwnersAsync(string itemKey, ListingRequest request, CancellationToken ct, string[]? libraryIds = null);

    /// <summary>Resumes one bounded initial plan-header page; lifecycle triggers cover concurrent changes.</summary>
    /// <param name="limit">One to one hundred plan headers.</param>
    /// <param name="ct">Worker cancellation.</param>
    /// <returns>True once durable initial preparation is complete.</returns>
    Task<bool> CatchUpAsync(int limit, CancellationToken ct);
}
