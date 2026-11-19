using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Contracts;

/// <summary>Bounded administrator/history listings with storage-owned, allowlisted query fields.</summary>
public interface IDocumentListing
{
    /// <summary>Returns a keyset page without materializing the complete document collection.</summary>
    /// <typeparam name="T">An allowlisted listing entity type.</typeparam>
    /// <param name="request">The bounded search, filtering and cursor controls.</param>
    /// <param name="personId">An optional restriction to one person's documents.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller.</param>
    /// <returns>One matching document page without an exact total.</returns>
    Task<CursorPage<T>> ReadAsync<T>(ListingRequest request, string? personId = null, CancellationToken cancellationToken = default) where T : Entity;
    /// <summary>Reads one administrator-only frozen target page, bound to its exact plan and revision.</summary>
    /// <param name="batchId">The owning plan identifier.</param>
    /// <param name="revision">The displayed frozen plan revision.</param>
    /// <param name="version">The displayed record version, when supplied.</param>
    /// <param name="request">Search across all frozen titles and a bounded cursor page.</param>
    /// <param name="cancellationToken">Caller cancellation.</param>
    Task<CursorPage<CleanupTarget>> CleanupTargetsAsync(string batchId, int revision, string? version, ListingRequest request, CancellationToken cancellationToken = default);

    /// <summary>Counts active, terminal and actionable plans across all pages, honoring durable cancellation.</summary>
    Task<CleanupPlanCounts> CleanupCountsAsync(CancellationToken cancellationToken = default);
}
