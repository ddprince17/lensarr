using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Contracts;

/// <summary>Indexed local permission metadata reads, without provider requests or playback scans.</summary>
public interface ILibraryAccessQueries
{
    /// <summary>Reads one canonical person's current accounts and permission metadata coherently.</summary>
    /// <param name="personId">The canonical person identifier.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>One current permission context, or null when the profile is unavailable.</returns>
    Task<LibraryAccessContext?> ContextAsync(string personId, CancellationToken ct);

    /// <summary>Searches known library names and connection names before bounded pagination.</summary>
    /// <param name="search">A bounded literal search string.</param>
    /// <param name="after">The last stable qualified key.</param>
    /// <param name="pageSize">The requested page size, at most 100.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>One page of known local library choices.</returns>
    Task<CursorPage<LibraryAccessChoice>> CatalogAsync(string search, string after, int pageSize, CancellationToken ct);
}
