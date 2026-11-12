using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Contracts;

/// <summary>Bounded reads of retained Seerr requests for a canonical movie or series.</summary>
public interface IMediaRequesterQueries
{
    /// <summary>Reads retained request events and credential-free import health without contacting a provider.</summary>
    /// <param name="titleKey">The canonical root movie or series key.</param>
    /// <param name="request">The bounded page size and continuation cursor; independent of viewing periods.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller.</param>
    /// <returns>One page of request events and the configured Seerr sources.</returns>
    Task<MediaRequesterReport> ReadAsync(string titleKey, ListingRequest request, CancellationToken cancellationToken = default);
    /// <summary>Reads only retained requests explicitly related to the exact catalog season.</summary>
    /// <param name="rootKey">Canonical root identity.</param>
    /// <param name="scopeKey">Validated root, season or episode identity.</param>
    /// <param name="request">Bounded continuation controls.</param>
    /// <param name="cancellationToken">Caller cancellation.</param>
    /// <returns>The unchanged report envelope with original request scope provenance.</returns>
    Task<MediaRequesterReport> ReadScopeAsync(string rootKey, string scopeKey, ListingRequest request, CancellationToken cancellationToken = default);
}
