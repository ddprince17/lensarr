using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Contracts;

/// <summary>Indexed private-notice reads with canonical authorization evidence, independent of identity cookies.</summary>
public interface IPublicNoticeQueries
{
    /// <summary>Reads canonical capability bindings without loading items or catalog history.</summary>
    /// <param name="grantId">The SHA-256 bearer hash.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>Current bindings, or null when unavailable.</returns>
    Task<PublicNoticeAccess?> AccessAsync(string grantId, CancellationToken ct);
    /// <summary>Reads one bounded frozen page, exact search count and displayed-scope verification in one transaction.</summary>
    /// <param name="grantId">The SHA-256 bearer hash.</param>
    /// <param name="search">Normalized safe word-prefix search.</param>
    /// <param name="after">The last displayed frozen position, or minus one.</param>
    /// <param name="pageSize">The validated page size, at most fifty.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <param name="filter">The captured section to display, without changing recipient authority.</param>
    /// <returns>A bounded read and authorization evidence, or null when unavailable.</returns>
    Task<PublicNoticeRead?> PageAsync(string grantId, string search, int after, int pageSize, CancellationToken ct, NoticeItemFilter filter = NoticeItemFilter.All);
}
