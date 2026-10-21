using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Core;

/// <summary>Combines independent media-server durations without adding Plex totals to sessions from the same server.</summary>
public static class WatchTimeService
{
    /// <summary>Combines dated playback hours and applicable Plex totals while retaining each source's scope.</summary>
    /// <param name="snapshot">The coherent catalog, account, playback and server-total snapshot.</param>
    /// <param name="selected">Playback records already selected using source precedence.</param>
    /// <param name="now">The reporting instant used for rolling session windows.</param>
    /// <param name="days">The requested rolling window, or null for all available history.</param>
    /// <param name="personId">An optional canonical person to restrict both duration sources.</param>
    /// <returns>Requested-period hours and separately scoped Plex server totals with provenance.</returns>
    public static WatchTimeMetrics Calculate(LibrarySnapshot snapshot, PlayEvent[] selected, DateTimeOffset now,
        int? days = null, string? personId = null)
        => new WatchTimeCalculator(snapshot).Calculate(selected, now, days, personId);

    /// <summary>Explains each independent media server's contribution using the same selected playback evidence as the combined total.</summary>
    /// <param name="snapshot">The coherent catalog, accounts and server-total snapshot.</param>
    /// <param name="selected">Playback records after provider precedence and overlap removal.</param>
    /// <param name="settings">The qualification threshold used for recorded plays.</param>
    /// <param name="now">The reporting instant.</param>
    /// <param name="days">The requested rolling window, or null for all retained history.</param>
    /// <param name="personId">An optional canonical person to restrict the contributions.</param>
    /// <param name="mediaIds">Optional media-server connections linked to the person, including those without playback.</param>
    /// <returns>One bounded summary per enabled media server, with separate dashboard comparison totals.</returns>
    public static PersonActivitySource[] Sources(LibrarySnapshot snapshot, PlayEvent[] selected, AppSettings settings, DateTimeOffset now,
        int? days = null, string? personId = null, IReadOnlySet<string>? mediaIds = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(selected);
        ArgumentNullException.ThrowIfNull(settings);
        var connections = snapshot.Connections.ToDictionary(connection => connection.Id);
        var people = AnalyticsService.AccountPersonMap(snapshot);
        var events = selected.Where(play => (days is null || play.StartedAt >= now.AddDays(-days.Value)) &&
                (personId is null || people.GetValueOrDefault((play.ConnectionId, play.ExternalUserId)) == personId))
            .GroupBy(play => play.MediaServerConnectionId).ToDictionary(group => group.Key, group => group.ToArray());
        var duration = new WatchTimeCalculator(snapshot, people);
        return snapshot.Connections.Where(connection => connection.Enabled &&
                connection.Kind is ProviderKind.Plex or ProviderKind.Jellyfin && (mediaIds is null || mediaIds.Contains(connection.Id)))
            .OrderBy(connection => connection.Name).ThenBy(connection => connection.Id).Select(connection =>
            {
                var records = events.GetValueOrDefault(connection.Id) ?? [];
                return new PersonActivitySource
                {
                    ConnectionId = connection.Id,
                    Name = connection.Name,
                    Provider = connection.Kind,
                    EvidenceProviders = [.. records.Select(play => connections[play.ConnectionId].Kind).Distinct().Order()],
                    RecordedPlays = records.Count(play => play.ActiveSeconds >= settings.MinimumPlaySeconds) +
                        records.Count(play => play.Evidence == EvidenceKind.NativeHistory),
                    WatchTime = duration.Calculate(records, now, days, personId, connection.Id),
                    LastSuccessfulSync = connection.LastSuccessfulSync,
                    NeedsAttention = connection.Error is not null
                };
            }).ToArray();
    }
}
