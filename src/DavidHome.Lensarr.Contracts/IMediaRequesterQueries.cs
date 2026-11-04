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
}
