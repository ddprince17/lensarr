using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Core;

/// <summary>Computes canonical-person and title metrics using explicit playback-source precedence.</summary>
public sealed class AnalyticsService
{
    /// <summary>Maps root and episode source keys to logical movie or series identifiers.</summary>
    /// <param name="snapshot">The coherent imported catalog and evidence snapshot.</param>
    /// <returns>Connection-qualified source-item keys indexed to logical titles.</returns>
    public static Dictionary<string, string> ItemTitleMap(LibrarySnapshot snapshot)
    {
        var result = new Dictionary<string, string>();
        foreach (var identity in snapshot.Identities)
        {
            foreach (var id in identity.SourceItemIds)
            {
                result[id] = identity.Id;
            }
        }
        foreach (var episode in snapshot.Sources.Where(x => x.Kind == MediaKind.Episode && x.SeriesExternalId is not null))
        {
            if (result.TryGetValue(Identity.For(episode.ConnectionId, episode.SeriesExternalId!), out var title))
            {
                result[episode.Id] = title;
            }
        }
        return result;
    }

    /// <summary>Maps provider account keys through reviewed canonical-person merges.</summary>
    /// <param name="snapshot">The coherent imported catalog and evidence snapshot.</param>
    /// <returns>Connection-qualified account keys indexed to canonical person identifiers.</returns>
    public static Dictionary<string, string> UserPersonMap(LibrarySnapshot snapshot)
    {
        var people = snapshot.People.ToDictionary(x => x.Id);
        var result = snapshot.Users.ToDictionary(x => Identity.For(x.ConnectionId, x.ExternalId),
            x => Identity.PersonId(x.PersonId, people));
        foreach (var account in snapshot.Users.Where(user => user.ProviderAccountId is not null && user.ProviderAccountId != user.ExternalId))
        {
            // The authenticated owner directory verifies Plex's cloud ID as an alias for local account one.
            result[Identity.For(account.ConnectionId, account.ProviderAccountId!)] = Identity.PersonId(account.PersonId, people);
        }
        return result;
    }

    // A richer adapter replaces overlapping evidence from the same media server;
    // source aggregates and repeated mirrors never get added to playback sessions.
    /// <summary>Applies detailed-history authority, native-window precedence and sampled-session deduplication.</summary>
    /// <param name="snapshot">The coherent imported catalog and evidence snapshot.</param>
    /// <returns>Playback evidence selected without adding counters or administrative activity.</returns>
    public static PlayEvent[] SelectEvents(LibrarySnapshot snapshot)
    {
        var enabled = snapshot.Connections.Where(x => x.Enabled).ToDictionary(x => x.Id);
        var users = UserPersonMap(snapshot);
        string UserKey(PlayEvent e) => users.GetValueOrDefault(Identity.For(e.ConnectionId, e.ExternalUserId)) ??
            e.ConnectionId + ":" + e.ExternalUserId;
        var result = new List<PlayEvent>();
        foreach (var server in snapshot.Events.Where(x => enabled.ContainsKey(x.ConnectionId) && enabled.ContainsKey(x.MediaServerConnectionId))
            .GroupBy(x => x.MediaServerConnectionId))
        {
            var jellyfin = enabled[server.Key].Kind == ProviderKind.Jellyfin;
            bool SameViewer(PlayEvent a, PlayEvent b) => jellyfin ? a.ExternalUserId == b.ExternalUserId :
                UserKey(a) == UserKey(b) || a.ExternalUserId == b.ExternalUserId;
            var authority = enabled.Values.Where(x => x.Id == server.Key || x.MediaServerConnectionId == server.Key)
                .Where(x => x.DetailedHistoryFrom.HasValue && x.LastSuccessfulSync.HasValue)
                .OrderBy(x => x.Kind == ProviderKind.Tautulli ? 0 : 1).ThenBy(x => x.Id).FirstOrDefault();
            var rich = server.Where(x => x.Evidence == EvidenceKind.DetailedSession &&
                (authority is null || x.ConnectionId == authority.Id)).ToArray();
            result.AddRange(rich);
            var observed = server.Where(x => x.Evidence == EvidenceKind.ObservedSession)
                .Where(x => jellyfin || authority is null || !x.Finalized || x.StartedAt < authority.DetailedHistoryFrom ||
                    (x.EndedAt ?? x.StartedAt) > authority.LastSuccessfulSync)
                .Where(x => !rich.Any(r => (!jellyfin || ValidDuration(r)) && r.ExternalItemId == x.ExternalItemId &&
                    SameViewer(r, x) && Overlaps(r, x))).ToArray();
            result.AddRange(observed);
            result.AddRange(server.Where(x => x.Evidence == EvidenceKind.NativeHistory)
                // A successful plugin query does not prove it retained every session in that time range.
                .Where(x => jellyfin || authority is null || x.StartedAt < authority.DetailedHistoryFrom || x.StartedAt > authority.LastSuccessfulSync)
                .Where(x => !jellyfin || !rich.Any(r => ValidDuration(r) && r.ExternalItemId == x.ExternalItemId &&
                    SameViewer(r, x) && Overlaps(r, x)))
                .Where(x => !observed.Any(o => (!jellyfin || ValidDuration(o)) && o.ExternalItemId == x.ExternalItemId && SameViewer(o, x) && Overlaps(o, x))));
        }
        return result
            .GroupBy(x => Identity.For(x.MediaServerConnectionId, x.ExternalItemId, x.ExternalUserId,
                x.SessionGroupId ?? x.ExternalEventId, x.Evidence.ToString()))
            .Select(x => x.OrderByDescending(e => e.ActiveSeconds ?? -1).ThenByDescending(e => e.EndedAt).First()).ToArray();
    }

    private static bool Overlaps(PlayEvent a, PlayEvent b)
    {
        var aEnd = a.EndedAt ?? a.StartedAt.AddSeconds(a.ActiveSeconds ?? 0);
        var bEnd = b.EndedAt ?? b.StartedAt.AddSeconds(b.ActiveSeconds ?? 0);
        return a.StartedAt <= bEnd.AddSeconds(90) && b.StartedAt <= aEnd.AddSeconds(90);
    }

    private static bool ValidDuration(PlayEvent play) => play.ActiveSeconds is double seconds && double.IsFinite(seconds) && seconds >= 0;

    /// <summary>Computes title metrics without inflating qualified plays with native records or counters.</summary>
    /// <param name="snapshot">The coherent imported catalog and evidence snapshot.</param>
    /// <param name="settings">Editable application analytics or provider configuration.</param>
    /// <param name="now">The current evaluation or observation timestamp.</param>
    /// <param name="days">Optional rolling time window in days; null means all available history.</param>
    /// <param name="personId">The person identifier to resolve through reviewed canonical merge links.</param>
    /// <returns>Title statistics with separate evidence totals and unavailable duration retained as null.</returns>
    public TitleMetrics[] Titles(LibrarySnapshot snapshot, AppSettings settings, DateTimeOffset now,
        int? days = null, string? personId = null)
    {
        var titleMap = ItemTitleMap(snapshot);
        var userMap = UserPersonMap(snapshot);
        string? PersonFor(PlayEvent e) => userMap.GetValueOrDefault(Identity.For(e.ConnectionId, e.ExternalUserId));
        var allSelected = SelectEvents(snapshot);
        var selected = allSelected.Where(x => days is null || x.StartedAt >= now.AddDays(-days.Value))
            .Where(x => personId is null || PersonFor(x) == personId).ToArray();
        var eventGroups = selected.Where(x => titleMap.ContainsKey(Identity.For(x.MediaServerConnectionId, x.ExternalItemId)))
            .GroupBy(x => titleMap[Identity.For(x.MediaServerConnectionId, x.ExternalItemId)]).ToDictionary(x => x.Key, x => x.ToArray());
        var allEventGroups = snapshot.Events.Where(x => titleMap.ContainsKey(Identity.For(x.MediaServerConnectionId, x.ExternalItemId)))
            .Where(x => personId is null || PersonFor(x) == personId)
            .GroupBy(x => titleMap[Identity.For(x.MediaServerConnectionId, x.ExternalItemId)]).ToDictionary(x => x.Key, x => x.ToArray());
        var connections = snapshot.Connections.ToDictionary(x => x.Id);
        var duration = new SessionWatchTimeCalculator(snapshot);
        var counterGroups = snapshot.Counters.Where(x => titleMap.ContainsKey(Identity.For(x.ConnectionId, x.ExternalItemId)))
            .Where(x => personId is null || userMap.GetValueOrDefault(Identity.For(x.ConnectionId, x.ExternalUserId)) == personId)
            .GroupBy(x => titleMap[Identity.For(x.ConnectionId, x.ExternalItemId)]).ToDictionary(x => x.Key, x => x.ToArray());
        return snapshot.Titles.Select(item =>
        {
            var events = eventGroups.GetValueOrDefault(item.Key, []);
            var allEvents = allEventGroups.GetValueOrDefault(item.Key, []);
            var counters = counterGroups.GetValueOrDefault(item.Key, []);
            var time = duration.Calculate(events);
            var detailed = events.Where(x => x.Evidence != EvidenceKind.NativeHistory).ToArray();
            var latest = allEvents.Select(x => x.EndedAt ?? (DateTimeOffset?)x.StartedAt).Concat(counters.Select(x => x.LastPlayedAt)).Where(x => x.HasValue).ToArray();
            var reliable = item.Sources.All(x => connections.TryGetValue(x.ConnectionId, out var c) && c.Error is null &&
                c.LastSuccessfulSync is not null && c.HistoryReliableSince is not null && c.HistoryReliableSince <= now.AddDays(-365));
            return new TitleMetrics
            {
                Item = item,
                Plays = detailed.Count(x => x.ActiveSeconds >= settings.MinimumPlaySeconds),
                NativeHistoryPlays = events.Count(x => x.Evidence == EvidenceKind.NativeHistory),
                ProviderPlayCount = days is null && counters.Length > 0 ? counters.Sum(x => x.PlayCount) : null,
                WatchTime = time,
                UniqueViewers = events.Select(PersonFor).Concat(counters.Where(x => x.PlayCount > 0 &&
                    (days is null || x.LastPlayedAt >= now.AddDays(-days.Value))).Select(x => userMap.GetValueOrDefault(Identity.For(x.ConnectionId, x.ExternalUserId))))
                    .Where(x => x is not null).Distinct().Count(),
                Completions = detailed.Count(x => x.ProgressPercent >= 90),
                LastPlayedAt = latest.Length == 0 ? null : latest.Max(),
                ViewerIds = events.Select(PersonFor).Concat(counters.Where(x => x.PlayCount > 0 &&
                    (days is null || x.LastPlayedAt >= now.AddDays(-days.Value))).Select(x => userMap.GetValueOrDefault(Identity.For(x.ConnectionId, x.ExternalUserId))))
                    .Where(x => x is not null).Cast<string>().Distinct().ToArray(),
                HistoryReliable = reliable,
                HasResumePosition = counters.Any(x => x.HasResumePosition)
            };
        }).ToArray();
    }

    /// <summary>Computes preferences and activity for each canonical person with explicit evidence labels.</summary>
    /// <param name="snapshot">The coherent imported catalog and evidence snapshot.</param>
    /// <param name="settings">Editable application analytics or provider configuration.</param>
    /// <param name="now">The current evaluation or observation timestamp.</param>
    /// <param name="days">Optional rolling time window in days; null means all available history.</param>
    /// <returns>Canonical-person statistics, linked accounts and measured viewing duration where known.</returns>
    public PersonMetrics[] People(LibrarySnapshot snapshot, AppSettings settings, DateTimeOffset now, int? days = null)
    {
        var map = UserPersonMap(snapshot);
        var itemMap = ItemTitleMap(snapshot);
        var allEvents = SelectEvents(snapshot);
        var events = allEvents.Where(x => days is null || x.StartedAt >= now.AddDays(-days.Value)).ToArray();
        return snapshot.People.Where(x => x.MergedIntoId is null).Select(person =>
        {
            var accounts = snapshot.Users.Where(x => map.GetValueOrDefault(Identity.For(x.ConnectionId, x.ExternalId)) == person.Id).ToArray();
            var hasEvidence = snapshot.Events.Any(x => map.GetValueOrDefault(Identity.For(x.ConnectionId, x.ExternalUserId)) == person.Id) ||
                snapshot.WatchTimes.Any(total => total.Users.Any(user =>
                    map.GetValueOrDefault(Identity.For(total.ConnectionId, user.ExternalUserId)) == person.Id &&
                    (user.MovieSeconds > 0 || user.SeriesSeconds > 0))) ||
                snapshot.Counters.Any(x => map.GetValueOrDefault(Identity.For(x.ConnectionId, x.ExternalUserId)) == person.Id &&
                    (x.PlayCount > 0 || x.LastPlayedAt.HasValue || x.HasResumePosition)) ||
                snapshot.Requests.Any(x => accounts.Any(account => account.ConnectionId == x.ConnectionId && account.ExternalId == x.ExternalUserId));
            var identityAccounts = accounts.Length > 0 ? accounts : snapshot.Users.Where(account => account.PersonId == person.Id).ToArray();
            if (!ImportedPerson.IsVisible(person, identityAccounts, hasEvidence))
            {
                return null;
            }
            var plays = events.Where(x => map.GetValueOrDefault(Identity.For(x.ConnectionId, x.ExternalUserId)) == person.Id).ToArray();
            var titlePlays = plays.Where(x => itemMap.ContainsKey(Identity.For(x.MediaServerConnectionId, x.ExternalItemId)))
                .GroupBy(x => itemMap[Identity.For(x.MediaServerConnectionId, x.ExternalItemId)])
                .Select(x => (Title: snapshot.Titles.FirstOrDefault(t => t.Key == x.Key), Count: x.Count()))
                .Where(x => x.Title is not null).OrderByDescending(x => x.Count).ToArray();
            var enabled = snapshot.Connections.Where(x => x.Enabled).Select(x => x.Id).ToHashSet();
            var counters = snapshot.Counters.Where(x => enabled.Contains(x.ConnectionId) &&
                map.GetValueOrDefault(Identity.For(x.ConnectionId, x.ExternalUserId)) == person.Id && x.PlayCount > 0).ToArray();
            var counterTitles = counters.Where(x => itemMap.ContainsKey(Identity.For(x.ConnectionId, x.ExternalItemId)))
                .GroupBy(x => itemMap[Identity.For(x.ConnectionId, x.ExternalItemId)])
                .Select(x => (Title: snapshot.Titles.FirstOrDefault(t => t.Key == x.Key), Count: x.Sum(c => c.PlayCount)))
                .Where(x => x.Title is not null).OrderByDescending(x => x.Count).ToArray();
            var favorites = titlePlays.Length > 0 ? titlePlays : counterTitles;
            var last = plays.Select(x => (DateTimeOffset?)x.StartedAt).Concat(counters.Select(x => x.LastPlayedAt)).Where(x => x.HasValue).ToArray();
            return new PersonMetrics
            {
                Person = person with { Name = ImportedPerson.DisplayName(person, accounts) },
                Plays = plays.Count(x => x.ActiveSeconds >= settings.MinimumPlaySeconds),
                NativeHistoryPlays = plays.Count(x => x.Evidence == EvidenceKind.NativeHistory),
                ProviderPlayCount = days is null && counters.Length > 0 ? counters.Sum(x => x.PlayCount) : null,
                FavoriteBasis = favorites.Length == 0 ? "awaiting watch history" : titlePlays.Length > 0 ?
                    plays.All(play => play.Evidence == EvidenceKind.NativeHistory) ? "native watch records" : "recorded sessions" : "provider counters (all time)",
                WatchTime = WatchTimeService.Calculate(snapshot, allEvents, now, days, person.Id),
                UniqueTitles = titlePlays.Where(x => x.Title is not null).Select(x => x.Title!.Key).Concat(
                    counters.Where(x => days is null || x.LastPlayedAt >= now.AddDays(-days.Value))
                        .Select(x => itemMap.GetValueOrDefault(Identity.For(x.ConnectionId, x.ExternalItemId))).Where(x => x is not null).Cast<string>()).Distinct().Count(),
                FavoriteMovie = favorites.FirstOrDefault(x => x.Title!.Kind == MediaKind.Movie).Title?.Title,
                FavoriteSeries = favorites.FirstOrDefault(x => x.Title!.Kind == MediaKind.Series).Title?.Title,
                LastPlayedAt = last.Length == 0 ? null : last.Max(),
                Accounts = accounts
            };
        }).OfType<PersonMetrics>().OrderByDescending(x => x.RecordedPlays).ThenByDescending(x => x.WatchHours)
            .ThenByDescending(x => x.NativeHistoryPlays).ThenByDescending(x => x.ProviderPlayCount).ToArray();
    }
}
