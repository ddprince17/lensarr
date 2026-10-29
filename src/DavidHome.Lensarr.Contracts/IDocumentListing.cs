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
    /// <summary>Counts active, terminal and actionable plans across all pages, honoring durable cancellation.</summary>
    Task<CleanupPlanCounts> CleanupCountsAsync(CancellationToken cancellationToken = default);
}
