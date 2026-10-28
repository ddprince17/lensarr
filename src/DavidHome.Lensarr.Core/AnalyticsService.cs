using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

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
        => AccountPersonMap(snapshot).ToDictionary(account => Identity.For(account.Key.ConnectionId, account.Key.ExternalId), account => account.Value);

    internal static Dictionary<(string ConnectionId, string ExternalId), string> AccountPersonMap(LibrarySnapshot snapshot)
    {
        var people = snapshot.People.ToDictionary(x => x.Id);
        var result = snapshot.Users.ToDictionary(x => (x.ConnectionId, x.ExternalId),
            x => Identity.PersonId(x.PersonId, people));
        foreach (var account in snapshot.Users.Where(user => user.ProviderAccountId is not null && user.ProviderAccountId != user.ExternalId))
        {
            // The authenticated owner directory verifies Plex's cloud ID as an alias for local account one.
            result[(account.ConnectionId, account.ProviderAccountId!)] = Identity.PersonId(account.PersonId, people);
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
            var rejectedItems = server.Where(play => play.ContentIdentityMismatch && play.ConnectionId == authority?.Id)
                .Select(play => play.ExternalItemId).ToHashSet();
            var verified = server.Where(play => !play.ContentIdentityMismatch).ToArray();
            var rich = verified.Where(x => x.Evidence == EvidenceKind.DetailedSession &&
                (authority is null || x.ConnectionId == authority.Id)).ToArray();
            result.AddRange(rich);
            var observed = verified.Where(x => x.Evidence == EvidenceKind.ObservedSession)
                .Where(x => jellyfin || authority is null || rejectedItems.Contains(x.ExternalItemId) || !x.Finalized || x.StartedAt < authority.DetailedHistoryFrom ||
                    (x.EndedAt ?? x.StartedAt) > authority.LastSuccessfulSync)
                .Where(x => !rich.Any(r => (!jellyfin || ValidDuration(r)) && r.ExternalItemId == x.ExternalItemId &&
                    SameViewer(r, x) && Overlaps(r, x))).ToArray();
            result.AddRange(observed);
            result.AddRange(verified.Where(x => x.Evidence == EvidenceKind.NativeHistory)
                // A successful plugin query does not prove it retained every session in that time range.
                .Where(x => jellyfin || authority is null || rejectedItems.Contains(x.ExternalItemId) || x.StartedAt < authority.DetailedHistoryFrom || x.StartedAt > authority.LastSuccessfulSync)
                .Where(x => !jellyfin && !rejectedItems.Contains(x.ExternalItemId) || !rich.Any(r => (!jellyfin || ValidDuration(r)) && r.ExternalItemId == x.ExternalItemId &&
                    SameViewer(r, x) && Overlaps(r, x)))
                .Where(x => !observed.Any(o => (!jellyfin || ValidDuration(o)) && o.ExternalItemId == x.ExternalItemId && SameViewer(o, x) && Overlaps(o, x))));
        }
        return
        [
            .. result
                .GroupBy(x => Identity.For(x.MediaServerConnectionId, x.ExternalItemId, x.ExternalUserId,
                    x.SessionGroupId ?? x.ExternalEventId, x.Evidence.ToString()))
                .Select(x => x.OrderByDescending(e => e.ActiveSeconds ?? -1).ThenByDescending(e => e.EndedAt).First())
        ];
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
        var index = new AnalyticsIndex(snapshot);
        var selected = index.Events.Where(play => days is null || play.StartedAt >= now.AddDays(-days.Value))
            .Where(play => personId is null || index.PersonFor(play) == personId).ToLookup(index.TitleFor);
        var history = snapshot.Events.Where(play => personId is null || index.PersonFor(play) == personId).ToLookup(index.TitleFor);
        var counters = snapshot.Counters.Where(counter => personId is null || index.PersonFor(counter) == personId).ToLookup(index.TitleFor);
        var calculator = new TitleMetricsCalculator(snapshot, index);
        return
        [
            .. snapshot.Titles.Select(item => calculator.Calculate(item, [.. selected[item.Key]], [.. history[item.Key]],
                [.. counters[item.Key]], settings, now, days))
        ];
    }

    /// <summary>Computes every viewer of one title in a single evidence pass instead of recomputing the library for each person.</summary>
    /// <param name="snapshot">The coherent imported catalog and evidence snapshot.</param>
    /// <param name="key">The canonical title identifier.</param>
    /// <param name="settings">The playback qualification settings.</param>
    /// <param name="now">The current reporting instant.</param>
    /// <param name="days">The rolling period, or null for all retained history.</param>
    /// <returns>People with positive recorded plays in the selected period, in the same order as its viewer report.</returns>
    public TitleViewerMetrics[] Viewers(LibrarySnapshot snapshot, string key, AppSettings settings, DateTimeOffset now, int? days = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(settings);
        var index = new AnalyticsIndex(snapshot);
        var item = index.Titles.GetValueOrDefault(key) ?? throw new ReportingException("Title not found.", 404);
        var events = index.Events.Where(play => index.TitleFor(play) == key &&
            (days is null || play.StartedAt >= now.AddDays(-days.Value))).ToLookup(index.PersonFor);
        var history = snapshot.Events.Where(play => index.TitleFor(play) == key).ToLookup(index.PersonFor);
        var counters = snapshot.Counters.Where(counter => index.TitleFor(counter) == key).ToLookup(index.PersonFor);
        var accounts = snapshot.Users.ToLookup(account => account.PersonId);
        var calculator = new TitleMetricsCalculator(snapshot, index);
        return
        [
            .. snapshot.People.Where(person => person.MergedIntoId is null).Select(person =>
                {
                    var metric = calculator.Calculate(item, [.. events[person.Id]], [.. history[person.Id]],
                        [.. counters[person.Id]], settings, now, days);
                    return new TitleViewerMetrics
                    {
                        Id = person.Id,
                        Name = ImportedPerson.DisplayName(person, [.. accounts[person.Id]]),
                        Plays = metric.Plays,
                        NativeHistoryPlays = metric.NativeHistoryPlays,
                        ProviderPlayCount = metric.ProviderPlayCount,
                        WatchTime = metric.WatchTime,
                        LastPlayedAt = metric.LastPlayedAt
                    };
                }).Where(viewer => viewer.RecordedPlays > 0)
                .OrderByDescending(viewer => viewer.RecordedPlays).ThenByDescending(viewer => viewer.ProviderPlayCount)
        ];
    }

    /// <summary>Computes preferences and activity for each canonical person with explicit evidence labels.</summary>
    /// <param name="snapshot">The coherent imported catalog and evidence snapshot.</param>
    /// <param name="settings">Editable application analytics or provider configuration.</param>
    /// <param name="now">The current evaluation or observation timestamp.</param>
    /// <param name="days">Optional rolling time window in days; null means all available history.</param>
    /// <returns>Canonical-person statistics, linked accounts and measured viewing duration where known.</returns>
    public PersonMetrics[] People(LibrarySnapshot snapshot, AppSettings settings, DateTimeOffset now, int? days = null)
    {
        var index = new AnalyticsIndex(snapshot);
        var events = index.Events.Where(play => days is null || play.StartedAt >= now.AddDays(-days.Value)).ToLookup(index.PersonFor);
        var enabled = snapshot.Connections.Where(connection => connection.Enabled).Select(connection => connection.Id).ToHashSet();
        var counters = snapshot.Counters.Where(counter => enabled.Contains(counter.ConnectionId) && counter.PlayCount > 0).ToLookup(index.PersonFor);
        var accounts = snapshot.Users.ToLookup(account => index.People.GetValueOrDefault((account.ConnectionId, account.ExternalId)));
        var originalAccounts = snapshot.Users.ToLookup(account => account.PersonId);
        var actualAccounts = snapshot.Users.ToDictionary(account => (account.ConnectionId, account.ExternalId),
            account => index.People.GetValueOrDefault((account.ConnectionId, account.ExternalId)));
        // Resolve evidence once. Empty counters never require another full scan for every imported person.
        var evidence = snapshot.Events.Select(index.PersonFor)
            .Concat(snapshot.WatchTimes.SelectMany(total => total.Users.Where(user => user.MovieSeconds > 0 || user.SeriesSeconds > 0)
                .Select(user => index.People.GetValueOrDefault((total.ConnectionId, user.ExternalUserId)))))
            .Concat(snapshot.Counters.Where(counter => counter.PlayCount > 0 || counter.LastPlayedAt.HasValue || counter.HasResumePosition).Select(index.PersonFor))
            .Concat(snapshot.Requests.Select(request => actualAccounts.GetValueOrDefault((request.ConnectionId, request.ExternalUserId))))
            .OfType<string>().ToHashSet();
        var watchTime = new WatchTimeCalculator(snapshot, index.People);
        return
        [
            .. snapshot.People.Where(person => person.MergedIntoId is null).Select(person =>
                {
                    var linkedAccounts = accounts[person.Id].ToArray();
                    var identityAccounts = linkedAccounts.Length > 0 ? linkedAccounts : [.. originalAccounts[person.Id]];
                    if (!ImportedPerson.IsVisible(person, identityAccounts, evidence.Contains(person.Id)))
                    {
                        return null;
                    }
                    var plays = events[person.Id].ToArray();
                    var userCounters = counters[person.Id].ToArray();
                    var titlePlays = plays.Select(index.TitleFor).OfType<string>().GroupBy(key => key)
                        .Select(group => (Title: index.Titles.GetValueOrDefault(group.Key), Count: group.Count()))
                        .Where(row => row.Title is not null).OrderByDescending(row => row.Count).ToArray();
                    var counterTitles = userCounters.Where(counter => index.TitleFor(counter) is not null).GroupBy(counter => index.TitleFor(counter)!)
                        .Select(group => (Title: index.Titles.GetValueOrDefault(group.Key), Count: group.Sum(counter => counter.PlayCount)))
                        .Where(row => row.Title is not null).OrderByDescending(row => row.Count).ToArray();
                    var favorites = titlePlays.Length > 0 ? titlePlays : counterTitles;
                    var last = plays.Select(play => (DateTimeOffset?)play.StartedAt).Concat(userCounters.Select(counter => counter.LastPlayedAt)).Where(date => date.HasValue)
                        .ToArray();
                    return new PersonMetrics
                    {
                        Person = person with { Name = ImportedPerson.DisplayName(person, linkedAccounts) },
                        Plays = plays.Count(play => play.ActiveSeconds >= settings.MinimumPlaySeconds),
                        NativeHistoryPlays = plays.Count(play => play.Evidence == EvidenceKind.NativeHistory),
                        ProviderPlayCount = days is null && userCounters.Length > 0 ? userCounters.Sum(counter => counter.PlayCount) : null,
                        FavoriteBasis = favorites.Length == 0 ? "awaiting watch history" :
                            titlePlays.Length > 0 ? plays.All(play => play.Evidence == EvidenceKind.NativeHistory) ? "native watch records" : "recorded sessions" :
                            "provider counters (all time)",
                        WatchTime = watchTime.Calculate(plays, now, days, person.Id),
                        UniqueTitles = titlePlays.Select(row => row.Title!.Key).Concat(userCounters
                            .Where(counter => days is null || counter.LastPlayedAt >= now.AddDays(-days.Value)).Select(index.TitleFor).OfType<string>()).Distinct().Count(),
                        FavoriteMovie = favorites.FirstOrDefault(row => row.Title!.Kind == MediaKind.Movie).Title?.Title,
                        FavoriteSeries = favorites.FirstOrDefault(row => row.Title!.Kind == MediaKind.Series).Title?.Title,
                        LastPlayedAt = last.Length == 0 ? null : last.Max(),
                        Accounts = linkedAccounts
                    };
                }).OfType<PersonMetrics>().OrderByDescending(person => person.RecordedPlays).ThenByDescending(person => person.WatchHours)
                .ThenByDescending(person => person.NativeHistoryPlays).ThenByDescending(person => person.ProviderPlayCount)
        ];
    }
}
