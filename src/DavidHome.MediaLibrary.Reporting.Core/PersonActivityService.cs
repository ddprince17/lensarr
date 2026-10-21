using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Core;

/// <summary>Explains a person's existing statistics without adding overlapping provider totals.</summary>
/// <param name="analytics">The provider-aware, canonical-person analytics calculator.</param>
public sealed class PersonActivityService(AnalyticsService analytics)
{
    private readonly AnalyticsService _analytics = analytics ?? throw new ArgumentNullException(nameof(analytics));

    /// <summary>Builds a fresh person report with paged selected history and media-server contributions.</summary>
    /// <param name="snapshot">The current catalog and retained evidence.</param>
    /// <param name="personId">The canonical person identifier.</param>
    /// <param name="settings">The playback qualification configuration.</param>
    /// <param name="now">The reporting instant.</param>
    /// <param name="days">The reporting window, or null for all retained history.</param>
    /// <param name="page">The requested one-based history page.</param>
    /// <param name="pageSize">The history page size, bounded to 100.</param>
    /// <returns>The period summary and explanatory details without credentials or paths.</returns>
    public PersonActivityReport Calculate(LibrarySnapshot snapshot, string personId, AppSettings settings, DateTimeOffset now,
        int? days = null, int page = 1, int pageSize = 20)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentException.ThrowIfNullOrWhiteSpace(personId);
        ArgumentNullException.ThrowIfNull(settings);
        var person = _analytics.People(snapshot, settings, now, days).SingleOrDefault(person => person.Person.Id == personId)
            ?? throw new ReportingException("Person not found.", 404);
        var index = new AnalyticsIndex(snapshot);
        var connections = snapshot.Connections.ToDictionary(connection => connection.Id);
        var events = index.Events.Where(play => index.PersonFor(play) == personId &&
                (days is null || play.StartedAt >= now.AddDays(-days.Value)))
            .OrderByDescending(play => play.StartedAt).ThenBy(play => play.Id, StringComparer.Ordinal).ToArray();
        var mediaIds = person.Accounts.Where(account => connections.TryGetValue(account.ConnectionId, out var connection) && connection.Enabled)
            .Select(account => connections[account.ConnectionId]).Select(connection =>
                connection.Kind is ProviderKind.Plex or ProviderKind.Jellyfin ? connection.Id : connection.MediaServerConnectionId)
            .OfType<string>().Concat(events.Select(play => play.MediaServerConnectionId)).ToHashSet();
        var duration = new WatchTimeCalculator(snapshot, index.People);
        var sources = snapshot.Connections.Where(connection => connection.Enabled && mediaIds.Contains(connection.Id) &&
            connection.Kind is ProviderKind.Plex or ProviderKind.Jellyfin).OrderBy(connection => connection.Name).Select(connection =>
        {
            var selected = events.Where(play => play.MediaServerConnectionId == connection.Id).ToArray();
            return new PersonActivitySource
            {
                ConnectionId = connection.Id,
                Name = connection.Name,
                Provider = connection.Kind,
                EvidenceProviders = selected.Select(play => connections[play.ConnectionId].Kind).Distinct().Order().ToArray(),
                RecordedPlays = selected.Count(play => play.ActiveSeconds >= settings.MinimumPlaySeconds) +
                    selected.Count(play => play.Evidence == EvidenceKind.NativeHistory),
                WatchTime = duration.Calculate(selected, now, days, personId, connection.Id),
                LastSuccessfulSync = connection.LastSuccessfulSync,
                NeedsAttention = connection.Error is not null
            };
        }).ToArray();
        pageSize = Math.Clamp(pageSize, 1, 100);
        page = Math.Clamp(page, 1, Math.Max(1, (events.Length - 1) / pageSize + 1));
        var sourceItems = snapshot.Sources.ToDictionary(source => (source.ConnectionId, source.ExternalId));
        var sessionDuration = new SessionWatchTimeCalculator(snapshot);
        var activity = events.Skip((page - 1) * pageSize).Take(pageSize).Select(play =>
        {
            var source = sourceItems.GetValueOrDefault((play.MediaServerConnectionId, play.ExternalItemId));
            var title = index.TitleFor(play) is { } key ? index.Titles.GetValueOrDefault(key) : null;
            return new PersonWatchActivity
            {
                Id = play.Id,
                Title = source?.Title ?? play.Title ?? title?.Title ?? "Unavailable title",
                SeriesTitle = source?.Kind == MediaKind.Episode ? title?.Title : null,
                Kind = source?.Kind ?? title?.Kind,
                StartedAt = play.StartedAt,
                MediaServer = connections[play.MediaServerConnectionId].Kind,
                Provider = connections[play.ConnectionId].Kind,
                Evidence = play.Evidence,
                Qualified = play.ActiveSeconds >= settings.MinimumPlaySeconds,
                WatchTime = sessionDuration.Calculate([play])
            };
        }).ToArray();
        return new PersonActivityReport
        {
            Person = person,
            Activity = new(activity, events.Length, page, pageSize),
            Sources = sources,
            RequestCounts = snapshot.Requests.Where(request => connections.TryGetValue(request.ConnectionId, out var connection) &&
                    connection.Enabled && index.People.GetValueOrDefault((request.ConnectionId, request.ExternalUserId)) == personId)
                .GroupBy(request => request.ConnectionId).ToDictionary(group => group.Key, group => group.Count())
        };
    }
}
