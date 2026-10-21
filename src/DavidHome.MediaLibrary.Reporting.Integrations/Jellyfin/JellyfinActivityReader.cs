using System.Globalization;
using System.Net;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Integrations.Jellyfin;

/// <summary>Imports dated playback starts and stops from core Jellyfin, independently of Playback Reporting.</summary>
/// <param name="http">Factory-managed typed provider transport.</param>
internal sealed class JellyfinActivityReader(PlatformHttp http)
{
    private readonly PlatformHttp _http = http ?? throw new ArgumentNullException(nameof(http));
    private const int MaximumEntries = 2_000_000;
    internal const int HistoryVersion = 1;

    internal async Task<JellyfinActivityHistory> ReadAsync(Connection connection, DateTimeOffset? since,
        IReadOnlyList<SourceItem> items, CancellationToken ct)
    {
        var until = DateTimeOffset.UtcNow;
        var from = connection.ActivityHistoryVersion >= HistoryVersion && since.HasValue
            ? since.Value - JellyfinActivityMatcher.MaximumInterval : until.AddDays(-connection.HistoryImportDays);
        JellyfinActivityLogEntry[][] pages;
        try
        {
            // Some Jellyfin releases use a substring type filter, so the first query can also contain stops.
            pages = await Task.WhenAll(ReadTypeAsync(connection, "VideoPlayback", from, until, ct),
                ReadTypeAsync(connection, "VideoPlaybackStopped", from, until, ct)).ConfigureAwait(false);
        }
        catch (PlatformResponseException ex) when (ex.ProviderStatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
        {
            return new JellyfinActivityHistory([], false,
                "Native playback activity is unavailable. Use a Jellyfin administrator API key with activity-log access. Previously imported evidence is retained.");
        }
        var entries = pages.SelectMany(page => page).GroupBy(entry => entry.Id).Select(group =>
        {
            if (group.Distinct().Count() != 1)
            {
                throw new ReportingException("Jellyfin returned conflicting activity identifiers; the previous history is preserved.", 502);
            }

            return group.First();
        });
        var events = JellyfinActivityMatcher.Match(connection, entries, items);
        var matched = events.Count(play => play.ActivityEstimatedSeconds.HasValue);
        return new JellyfinActivityHistory(events, true,
            $"Native playback activity: {events.Count} starts, {matched} matched intervals, {events.Count - matched} with unknown duration in this import. " +
            "Optional interval estimates include pauses and are capped at runtime when known; ambiguous pairs and gaps over 12 hours stay unknown.");
    }

    private async Task<JellyfinActivityLogEntry[]> ReadTypeAsync(Connection connection, string type,
        DateTimeOffset from, DateTimeOffset until, CancellationToken ct)
    {
        var result = new List<JellyfinActivityLogEntry>();
        var seen = new HashSet<long>();
        var received = 0;
        while (received < MaximumEntries)
        {
            var path = $"System/ActivityLog/Entries?type={type}&startIndex={received}&limit=500" +
                "&sortBy=DateCreated&sortOrder=Ascending" +
                "&minDate=" + Uri.EscapeDataString(from.ToString("O", CultureInfo.InvariantCulture)) +
                "&maxDate=" + Uri.EscapeDataString(until.ToString("O", CultureInfo.InvariantCulture));
            var page = await _http.GetAsync<JellyfinActivityLogPage>(connection, path, ct).ConfigureAwait(false);
            if (page.Items is null || page.TotalRecordCount is < 0)
            {
                throw new ReportingException("Unsupported Jellyfin activity page; the previous history is preserved.", 502);
            }

            if (page.Items.Length == 0)
            {
                if (page.TotalRecordCount > received)
                {
                    throw new ReportingException("Jellyfin returned an incomplete activity page; the previous history is preserved.", 502);
                }

                return [.. result];
            }
            received += page.Items.Length;
            if (received > MaximumEntries)
            {
                throw new ReportingException("Jellyfin activity pagination exceeded the supported import size.", 502);
            }

            foreach (var entry in page.Items)
            {
                ct.ThrowIfCancellationRequested();
                if (entry is null || entry.Id <= 0 || entry.Date is null || string.IsNullOrWhiteSpace(entry.Type))
                {
                    throw new ReportingException("Unsupported Jellyfin activity entry; the previous history is preserved.", 502);
                }

                if (!seen.Add(entry.Id))
                {
                    throw new ReportingException("Jellyfin repeated an activity page or identifier; the previous history is preserved.", 502);
                }
                // Do not trust substring filters or servers that ignore the requested date bounds.
                if (entry.Type == type && entry.Date >= from && entry.Date <= until)
                {
                    result.Add(entry);
                }
            }
            if (page.TotalRecordCount.HasValue && received >= page.TotalRecordCount)
            {
                return [.. result];
            }
        }
        throw new ReportingException("Jellyfin activity pagination exceeded the supported import size.", 502);
    }
}
