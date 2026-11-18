using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Contracts;

/// <summary>Compact administrator progress and retry metadata without protected mail materialization or history reads.</summary>
public interface INoticeDeliveryQueries
{
    /// <summary>Reads one bounded page, with optional exact current-plan scope and name/email search applied before paging.</summary>
    Task<NoticeDeliveryPage> ReadAsync(string? batchId, ListingRequest request, int maximumAttempts, DateTimeOffset now, CancellationToken ct);
}
