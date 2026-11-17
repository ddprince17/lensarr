using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

internal sealed class KeepQueryProbe(IPublicNoticeQueries inner) : IPublicNoticeQueries
{
    internal int InventoryReads { get; private set; }

    public Task<PublicNoticeAccess?> AccessAsync(string grantId, CancellationToken ct) => inner.AccessAsync(grantId, ct);

    public Task<PublicNoticeRead?> PageAsync(string grantId, string search, int after, int pageSize, CancellationToken ct, NoticeItemFilter filter = NoticeItemFilter.All, string? keepProofHash = null) =>
        inner.PageAsync(grantId, search, after, pageSize, ct, filter, keepProofHash);

    public Task<PublicNoticeKeepItem?> KeepItemAsync(string grantId, int position, CancellationToken ct)
    {
        InventoryReads++;
        return inner.KeepItemAsync(grantId, position, ct);
    }
}
