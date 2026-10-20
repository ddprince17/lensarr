using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Core;

/// <summary>Estimates the unaccounted portion of opted-in Jellyfin counters without creating dated sessions or adding overlapping hours.</summary>
public sealed class JellyfinCounterWatchTimeCalculator
{
    private readonly Dictionary<string, Connection> connections;
    private readonly Dictionary<string, SourceItem> sources;
    private readonly Dictionary<string, string> counterKeys;
    private readonly Dictionary<string, UsageCounter> latest;
    private readonly Dictionary<string, DateTimeOffset[]> recorded;

    /// <summary>Indexes counter aliases and selected playback once for repeated title, person and library projections.</summary>
    /// <param name="snapshot">The coherent catalog, connections and counter snapshots.</param>
    /// <param name="selected">All retained playback records after source precedence and stable-row deduplication.</param>
    public JellyfinCounterWatchTimeCalculator(LibrarySnapshot snapshot, IEnumerable<PlayEvent> selected)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(selected);
        connections = snapshot.Connections.Where(connection => connection.Enabled && connection.Kind == ProviderKind.Jellyfin && connection.EstimateWatchTime)
            .ToDictionary(connection => connection.Id);
        sources = snapshot.Sources.ToDictionary(source => Identity.For(source.ConnectionId, source.ExternalId));
        counterKeys = snapshot.Counters.Where(counter => connections.ContainsKey(counter.ConnectionId))
            .GroupBy(counter => Identity.For(counter.ConnectionId, counter.ExternalItemId, counter.ExternalUserId))
            .ToDictionary(group => group.Key, group => Key(group.OrderByDescending(counter => counter.ObservedAt).First()));
        latest = snapshot.Counters.Where(Eligible).GroupBy(CounterKey)
            .ToDictionary(group => group.Key, group => group.OrderByDescending(counter => counter.ObservedAt)
                .ThenBy(counter => counter.ExternalItemId, StringComparer.Ordinal).First());
        recorded = selected.Where(play => connections.ContainsKey(play.MediaServerConnectionId) && play.ConnectionId == play.MediaServerConnectionId)
            .GroupBy(play => counterKeys.GetValueOrDefault(Identity.For(play.MediaServerConnectionId, play.ExternalItemId, play.ExternalUserId)) ??
                ItemKey(play.MediaServerConnectionId, play.ExternalItemId, play.ExternalUserId))
            .ToDictionary(group => group.Key, group => group.Select(play => play.EndedAt ?? play.StartedAt).ToArray());
    }

    /// <summary>Adds full-runtime estimates for counter plays not already represented by the selected dated records.</summary>
    /// <param name="time">Measured and dated estimated hours for the same all-time scope.</param>
    /// <param name="counters">Counter rows already restricted to the requested person or logical title.</param>
    /// <returns>All-time hours with separate measured, estimated and counter-estimated portions.</returns>
    public WatchTimeMetrics AddTo(WatchTimeMetrics time, IEnumerable<UsageCounter> counters)
    {
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(counters);
        double seconds = 0;
        var estimated = 0;
        var missing = 0;
        foreach (var group in counters.Where(Eligible).GroupBy(CounterKey))
        {
            // A reset or newer snapshot wins; alternate versions sharing a provider user-data key are one counter.
            var counter = latest[group.Key];
            // Assign the shared counter to one source even if alternate versions have not reconciled into the same title.
            if (!group.Any(row => row.ExternalItemId == counter.ExternalItemId)) continue;
            var represented = recorded.GetValueOrDefault(group.Key, []).Count(date =>
                counter.ObservedAt == default || date <= counter.ObservedAt);
            var residual = Math.Max(0, counter.PlayCount - represented);
            if (residual == 0) continue;
            var runtime = sources[Identity.For(counter.ConnectionId, counter.ExternalItemId)].RuntimeSeconds;
            var contribution = runtime.GetValueOrDefault() * residual;
            if (runtime is > 0 && double.IsFinite(runtime.Value) && double.IsFinite(contribution) && double.IsFinite(seconds + contribution))
            {
                seconds += contribution;
                estimated += residual;
            }
            else
            {
                missing += residual;
            }
        }
        if (estimated == 0 && missing == 0) return time;
        return time with
        {
            Hours = time.Hours.HasValue || estimated > 0 ? (time.Hours ?? 0) + seconds / 3600 : null,
            EstimatedHours = time.EstimatedHours.HasValue || estimated > 0 ? (time.EstimatedHours ?? 0) + seconds / 3600 : null,
            EstimatedPlays = time.EstimatedPlays + estimated,
            CounterEstimatedHours = estimated > 0 ? seconds / 3600 : null,
            CounterEstimatedPlays = estimated,
            MissingDurationPlays = time.MissingDurationPlays + missing,
            Source = estimated > 0 ? time.Hours.HasValue
                ? time.Source + " and Jellyfin counter estimates (all time)"
                : "Jellyfin counter estimates (all time; full viewing assumed)" : time.Source
        };
    }

    private bool Eligible(UsageCounter counter) => connections.TryGetValue(counter.ConnectionId, out var connection) &&
        sources.TryGetValue(Identity.For(counter.ConnectionId, counter.ExternalItemId), out var source) &&
        source.Kind is MediaKind.Movie or MediaKind.Episode &&
        (connection.LibraryIds.Length == 0 || connection.LibraryIds.Contains(source.LibraryId));

    private string CounterKey(UsageCounter counter) => counterKeys[Identity.For(counter.ConnectionId, counter.ExternalItemId, counter.ExternalUserId)];

    private static string ItemKey(string connectionId, string itemId, string userId) => Identity.For(connectionId, userId, "item", itemId);

    private static string Key(UsageCounter counter) => string.IsNullOrWhiteSpace(counter.ProviderItemKey)
        ? ItemKey(counter.ConnectionId, counter.ExternalItemId, counter.ExternalUserId)
        : Identity.For(counter.ConnectionId, counter.ExternalUserId, "provider", counter.ProviderItemKey);
}
