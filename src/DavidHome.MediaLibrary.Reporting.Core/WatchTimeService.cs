using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Core;

/// <summary>Combines independent media-server durations without adding Plex totals to sessions from the same server.</summary>
public static class WatchTimeService
{
    /// <summary>Combines dated session hours, opted-in all-time Jellyfin counter estimates and applicable Plex totals while retaining each source's scope.</summary>
    /// <param name="snapshot">The coherent catalog, account, playback and server-total snapshot.</param>
    /// <param name="selected">Playback records already selected using source precedence.</param>
    /// <param name="now">The reporting instant used for rolling session windows.</param>
    /// <param name="days">The requested rolling window, or null for all available history.</param>
    /// <param name="personId">An optional canonical person to restrict both duration sources.</param>
    /// <returns>Requested-period hours and separately scoped Plex server totals with provenance.</returns>
    public static WatchTimeMetrics Calculate(LibrarySnapshot snapshot, PlayEvent[] selected, DateTimeOffset now,
        int? days = null, string? personId = null)
    {
        var connections = snapshot.Connections.Where(connection => connection.Enabled).ToDictionary(connection => connection.Id);
        var people = AnalyticsService.UserPersonMap(snapshot);
        var totals = snapshot.WatchTimes.Where(total => connections.TryGetValue(total.ConnectionId, out var connection) &&
            connection.Kind == ProviderKind.Plex && connection.ServerIdentity == total.ServerIdentity)
            .GroupBy(total => total.ConnectionId).Select(group => group.OrderByDescending(total => total.ObservedAt).First())
            .Select(total => (Snapshot: total, Users: total.Users.Where(user => personId is null ||
                people.GetValueOrDefault(Identity.For(total.ConnectionId, user.ExternalUserId)) == personId).ToArray()))
            .Where(total => total.Users.Length > 0).ToArray();
        var scopedEvents = selected.Where(play =>
            (days is null || play.StartedAt >= now.AddDays(-days.Value)) &&
            (personId is null || people.GetValueOrDefault(Identity.For(play.ConnectionId, play.ExternalUserId)) == personId)).ToArray();
        var calculator = new SessionWatchTimeCalculator(snapshot);
        HashSet<string> estimatedServers = days is null ? scopedEvents.GroupBy(play => play.MediaServerConnectionId)
            .Where(group => calculator.Calculate(group).EstimatedPlays > 0).Select(group => group.Key).ToHashSet() : [];
        // Keep the opted-in play-based calculation when it includes runtime estimates. Reported Plex totals remain a separate comparison.
        // Statistics contain no library/title identifiers. Only an unrestricted all-time view can use them as its primary duration.
        var applicable = days is null ? totals.Where(total => connections[total.Snapshot.ConnectionId].LibraryIds.Length == 0 &&
            !estimatedServers.Contains(total.Snapshot.ConnectionId)).ToArray() : [];
        var replacedServers = applicable.Select(total => total.Snapshot.ConnectionId).ToHashSet();
        var sessions = calculator.Calculate(scopedEvents.Where(play => !replacedServers.Contains(play.MediaServerConnectionId)));
        if (days is null)
        {
            var counters = snapshot.Counters.Where(counter => personId is null ||
                people.GetValueOrDefault(Identity.For(counter.ConnectionId, counter.ExternalUserId)) == personId);
            sessions = new JellyfinCounterWatchTimeCalculator(snapshot, selected).AddTo(sessions, counters);
        }
        var hasPlex = applicable.Length > 0;
        var hasMeasured = sessions.KnownHours.HasValue;
        double Hours(IEnumerable<ServerUserWatchTime> users) => users.Sum(user => (double)user.MovieSeconds + user.SeriesSeconds) / 3600;
        var source = (hasPlex, hasMeasured) switch
        {
            (true, true) => "Plex server totals and measured sessions on other servers",
            (true, false) => "Plex server totals (all time)",
            (false, true) => "Measured sessions",
            _ => "Duration unavailable"
        };
        if (sessions.EstimatedPlays > 0)
        {
            source = hasPlex || hasMeasured ? source + (sessions.CounterEstimatedPlays > 0
                ? " and Jellyfin counter estimates (all time)" : " and runtime estimates") : sessions.Source;
        }
        return sessions with
        {
            Hours = hasPlex || sessions.Hours.HasValue ? Hours(applicable.SelectMany(total => total.Users)) + (sessions.Hours ?? 0) : null,
            KnownHours = hasPlex || hasMeasured ? Hours(applicable.SelectMany(total => total.Users)) + (sessions.KnownHours ?? 0) : null,
            Source = source,
            PlexAllTimeHours = totals.Length > 0 ? Hours(totals.SelectMany(total => total.Users)) : null,
            PlexAllTimeMovieHours = totals.Length > 0 ? totals.SelectMany(total => total.Users).Sum(user => (double)user.MovieSeconds) / 3600 : null,
            PlexAllTimeSeriesHours = totals.Length > 0 ? totals.SelectMany(total => total.Users).Sum(user => (double)user.SeriesSeconds) / 3600 : null,
            PlexUpdatedAt = totals.Length > 0 ? totals.Min(total => total.Snapshot.ObservedAt) : null
        };
    }
}
