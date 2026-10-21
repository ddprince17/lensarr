using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Core;

/// <summary>Reuses duration and account indexes across person projections within one coherent reporting snapshot.</summary>
internal sealed class WatchTimeCalculator
{
    private readonly Dictionary<string, Connection> connections;
    private readonly IReadOnlyDictionary<(string ConnectionId, string ExternalId), string> people;
    private readonly SessionWatchTimeCalculator calculator;
    private readonly ServerWatchTime[] snapshots;

    internal WatchTimeCalculator(LibrarySnapshot snapshot,
        IReadOnlyDictionary<(string ConnectionId, string ExternalId), string>? people = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        connections = snapshot.Connections.Where(connection => connection.Enabled).ToDictionary(connection => connection.Id);
        this.people = people ?? AnalyticsService.AccountPersonMap(snapshot);
        calculator = new SessionWatchTimeCalculator(snapshot);
        snapshots =
        [
            .. snapshot.WatchTimes.Where(total => connections.TryGetValue(total.ConnectionId, out var connection) &&
                                                  connection.Kind == ProviderKind.Plex && connection.ServerIdentity == total.ServerIdentity)
                .GroupBy(total => total.ConnectionId).Select(group => group.OrderByDescending(total => total.ObservedAt).First())
        ];
    }

    internal WatchTimeMetrics Calculate(PlayEvent[] selected, DateTimeOffset now, int? days = null, string? personId = null, string? mediaServerId = null)
    {
        var totals = snapshots.Where(total => mediaServerId is null || total.ConnectionId == mediaServerId)
            .Select(total => (Snapshot: total, Users: total.Users.Where(user => personId is null ||
                people.GetValueOrDefault((total.ConnectionId, user.ExternalUserId)) == personId).ToArray()))
            .Where(total => total.Users.Length > 0).ToArray();
        var scopedEvents = selected.Where(play =>
            (mediaServerId is null || play.MediaServerConnectionId == mediaServerId) &&
            (days is null || play.StartedAt >= now.AddDays(-days.Value)) &&
            (personId is null || people.GetValueOrDefault((play.ConnectionId, play.ExternalUserId)) == personId)).ToArray();
        HashSet<string> estimatedServers = days is null ?
            [
                .. scopedEvents.GroupBy(play => play.MediaServerConnectionId)
                    .Where(group => calculator.Calculate(group).EstimatedPlays > 0).Select(group => group.Key)
            ]
            : [];
        // An opted-in estimate stays primary; unscoped Plex totals remain a separate comparison.
        var applicable = days is null ? totals.Where(total => connections[total.Snapshot.ConnectionId].LibraryIds.Length == 0 &&
            !estimatedServers.Contains(total.Snapshot.ConnectionId)).ToArray() : [];
        var replacedServers = applicable.Select(total => total.Snapshot.ConnectionId).ToHashSet();
        var sessions = calculator.Calculate(scopedEvents.Where(play => !replacedServers.Contains(play.MediaServerConnectionId)));
        var hasPlex = applicable.Length > 0;
        var hasMeasured = sessions.KnownHours.HasValue;
        static double Hours(IEnumerable<ServerUserWatchTime> users) => users.Sum(user => (double)user.MovieSeconds + user.SeriesSeconds) / 3600;
        var source = (hasPlex, hasMeasured) switch
        {
            (true, true) => "Plex server totals and measured sessions on other servers",
            (true, false) => "Plex server totals (all time)",
            (false, true) => "Measured sessions",
            _ => "Duration unavailable"
        };
        if (sessions.EstimatedPlays > 0)
        {
            source = hasPlex ? source + " and " + sessions.Source : sessions.Source;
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
