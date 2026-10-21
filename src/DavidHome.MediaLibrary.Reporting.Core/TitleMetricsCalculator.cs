using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Core;

/// <summary>Projects a title's already-grouped evidence without rebuilding catalog or account indexes for every viewer.</summary>
internal sealed class TitleMetricsCalculator
{
    private readonly Dictionary<string, Connection> connections;
    private readonly SessionWatchTimeCalculator duration;
    private readonly AnalyticsIndex index;

    internal TitleMetricsCalculator(LibrarySnapshot snapshot, AnalyticsIndex index)
    {
        connections = snapshot.Connections.ToDictionary(connection => connection.Id);
        duration = new SessionWatchTimeCalculator(snapshot);
        this.index = index;
    }

    internal TitleMetrics Calculate(CatalogTitle item, PlayEvent[] events, PlayEvent[] allEvents, UsageCounter[] counters,
        AppSettings settings, DateTimeOffset now, int? days)
    {
        var detailed = events.Where(play => play.Evidence != EvidenceKind.NativeHistory).ToArray();
        var latest = allEvents.Select(play => play.EndedAt ?? (DateTimeOffset?)play.StartedAt)
            .Concat(counters.Select(counter => counter.LastPlayedAt)).Where(date => date.HasValue).ToArray();
        var viewers = events.Select(index.PersonFor).Concat(counters.Where(counter => counter.PlayCount > 0 &&
                (days is null || counter.LastPlayedAt >= now.AddDays(-days.Value))).Select(index.PersonFor))
            .OfType<string>().Distinct().ToArray();
        return new TitleMetrics
        {
            Item = item,
            Plays = detailed.Count(play => play.ActiveSeconds >= settings.MinimumPlaySeconds),
            NativeHistoryPlays = events.Count(play => play.Evidence == EvidenceKind.NativeHistory),
            ProviderPlayCount = days is null && counters.Length > 0 ? counters.Sum(counter => counter.PlayCount) : null,
            WatchTime = duration.Calculate(events),
            UniqueViewers = viewers.Length,
            Completions = detailed.Count(play => play.ProgressPercent >= 90),
            LastPlayedAt = latest.Length == 0 ? null : latest.Max(),
            ViewerIds = viewers,
            HistoryReliable = item.Sources.All(source => connections.TryGetValue(source.ConnectionId, out var connection) && connection.Error is null &&
                connection.LastSuccessfulSync is not null && connection.HistoryReliableSince is not null && connection.HistoryReliableSince <= now.AddDays(-365)),
            HasResumePosition = counters.Any(counter => counter.HasResumePosition)
        };
    }
}
