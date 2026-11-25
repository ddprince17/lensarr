using System.Runtime.CompilerServices;
using System.Text.Json;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Integrations.Jellyfin;

/// <summary>Reads one Jellyfin catalog or user-counter page at a time without retaining copied JSON for the whole library.</summary>
/// <param name="http">The bounded typed provider transport with per-request authentication.</param>
internal sealed class JellyfinItemReader(PlatformHttp http)
{
    private readonly PlatformHttp _http = http ?? throw new ArgumentNullException(nameof(http));
    private const int MaximumItems = 2_000_000;

    /// <summary>Streams full catalog metadata or lightweight movie/episode user data through the same pagination checks.</summary>
    /// <param name="connection">The configured Jellyfin server.</param>
    /// <param name="parentId">The library or series whose descendants are required.</param>
    /// <param name="userId">The user whose counters are needed, or null for full catalog metadata.</param>
    /// <param name="kinds">Item kinds derived from the library collection type or the exact deletion subtree.</param>
    /// <param name="ct">Cancellation requested by the caller or a failed parallel import operation.</param>
    /// <param name="pageProcessed">Optional notification after a complete page has been processed.</param>
    /// <param name="searchTerm">Optional provider name filter within the same parent scope.</param>
    /// <returns>Page-owned rows that callers must consume before advancing the iterator.</returns>
    internal async IAsyncEnumerable<JsonElement> ReadAsync(Connection connection, string parentId, string? userId, MediaKind[] kinds,
        [EnumeratorCancellation] CancellationToken ct, Action<int>? pageProcessed = null, string? searchTerm = null)
    {
        var itemTypes = JellyfinMediaTypes.Filter(kinds);
        if (userId is null && kinds.Contains(MediaKind.Series))
        {
            itemTypes += ",Season";
        }
        if (itemTypes.Length == 0)
        {
            yield break;
        }

        var pageSize = userId is null ? 250 : 1000;
        var received = 0;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (received < MaximumItems)
        {
            var path = $"Items?parentId={Uri.EscapeDataString(parentId)}&recursive=true&startIndex={received}&limit={pageSize}&enableTotalRecordCount=true&includeItemTypes={itemTypes}&excludeItemTypes={JellyfinMediaTypes.BoxSet}&collapseBoxSetItems=false" +
                (userId is null
                    ? "&fields=DateCreated,Genres,Tags,ProviderIds,MediaSources,Path&enableUserData=false"
                    : "&enableImages=false&enableUserData=true&userId=" + Uri.EscapeDataString(userId));
            if (!string.IsNullOrEmpty(searchTerm))
            {
                path += "&searchTerm=" + Uri.EscapeDataString(searchTerm);
            }
            using var page = await _http.GetAsync(connection, path, ct).ConfigureAwait(false);
            var rows = page.RootElement.Get("Items");
            if (rows.ValueKind != JsonValueKind.Array)
            {
                throw new ReportingException("Unsupported Jellyfin item page; the previous catalog is preserved.", 502);
            }
            var count = rows.GetArrayLength();
            var total = page.RootElement.Int("TotalRecordCount", -1);
            if (count == 0)
            {
                if (total > received)
                {
                    throw new ReportingException("Jellyfin returned an incomplete item page; the previous catalog is preserved.", 502);
                }
                pageProcessed?.Invoke(count);
                yield break;
            }
            if (!seen.Add(rows[0].RequiredId("Id")))
            {
                throw new ReportingException("Jellyfin repeated an item page.", 502);
            }
            received += count;
            if (received > MaximumItems)
            {
                throw new ReportingException("Jellyfin pagination exceeded the supported import size.", 502);
            }
            foreach (var row in rows.EnumerateArray())
            {
                ct.ThrowIfCancellationRequested();
                row.RequiredId("Id");
                yield return row;
            }
            pageProcessed?.Invoke(count);
            if (total >= 0 && received >= total)
            {
                yield break;
            }
        }
        throw new ReportingException("Jellyfin pagination exceeded the supported import size.", 502);
    }
}
