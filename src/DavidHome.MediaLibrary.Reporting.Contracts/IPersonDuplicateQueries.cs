using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Contracts;

/// <summary>Bounded administrator-only duplicate suggestions from indexed person/account metadata.</summary>
public interface IPersonDuplicateQueries
{
    /// <summary>Returns one page of unresolved shared-email matches without calculating watch statistics.</summary>
    /// <param name="request">The bounded search, page size and continuation cursor.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>A bounded page of profile pairs, without an upfront total count.</returns>
    Task<CursorPage<PersonDuplicateSuggestion>> ReadAsync(ListingRequest request, CancellationToken ct = default);
}
