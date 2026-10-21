using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Core;

/// <summary>Calculates measured hours and optional runtime or native activity estimates after playback-source precedence.</summary>
public sealed class SessionWatchTimeCalculator
{
    private readonly Dictionary<string, Connection> connections;
    private readonly Dictionary<(string ConnectionId, string ExternalId), SourceItem> sources;

    /// <summary>Indexes the provider configuration and exact movie/episode catalog identities once for repeated calculations.</summary>
    /// <param name="snapshot">The coherent catalog and provider settings used for duration reporting.</param>
    public SessionWatchTimeCalculator(LibrarySnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        connections = snapshot.Connections.Where(connection => connection.Enabled).ToDictionary(connection => connection.Id);
        sources = snapshot.Sources.ToDictionary(source => (source.ConnectionId, source.ExternalId));
    }

    /// <summary>Retains measured seconds, optionally estimates Plex runtimes, and uses matched Jellyfin activity intervals without expanding counters.</summary>
    /// <param name="selected">Deduplicated playback records already restricted to the requested period, person and title.</param>
    /// <returns>Known and estimated hours with their source and coverage, without changing any playback evidence.</returns>
    public WatchTimeMetrics Calculate(IEnumerable<PlayEvent> selected)
    {
        ArgumentNullException.ThrowIfNull(selected);
        double knownSeconds = 0, estimatedSeconds = 0, activitySeconds = 0;
        var knownPlays = 0;
        var estimatedPlays = 0;
        var activityPlays = 0;
        var missingPlays = 0;
        foreach (var play in selected)
        {
            if (!connections.ContainsKey(play.ConnectionId) || !connections.TryGetValue(play.MediaServerConnectionId, out var server))
            {
                continue;
            }
            sources.TryGetValue((server.Id, play.ExternalItemId), out var source);
            if (server.LibraryIds.Length > 0 && (source is null || !server.LibraryIds.Contains(source.LibraryId)))
            {
                continue;
            }
            if (play.ActiveSeconds is double active && double.IsFinite(active) && active >= 0)
            {
                knownSeconds += active;
                knownPlays++;
                continue;
            }
            if (play.ActiveSeconds is null && server.Kind == ProviderKind.Jellyfin && server.EstimateWatchTime &&
                play.ConnectionId == server.Id && play.Evidence == EvidenceKind.NativeHistory &&
                source?.Kind is MediaKind.Movie or MediaKind.Episode &&
                play.ActivityEstimatedSeconds is double interval && double.IsFinite(interval) && interval >= 0)
            {
                activitySeconds += interval;
                activityPlays++;
                continue;
            }
            // Plex native history reports a watch, but does not supply paired playback times.
            // Runtime belongs to this exact movie/episode, never a series or another server's copy.
            var runtime = ValidRuntime(play.RuntimeSeconds) ? play.RuntimeSeconds : source?.RuntimeSeconds;
            var eligible = server.Kind == ProviderKind.Plex && play.Evidence == EvidenceKind.NativeHistory;
            if (play.ActiveSeconds is null && eligible && play.ConnectionId == server.Id &&
                server.EstimateWatchTime && source?.Kind != MediaKind.Series && ValidRuntime(runtime))
            {
                estimatedSeconds += runtime!.Value;
                estimatedPlays++;
            }
            else
            {
                missingPlays++;
            }
        }
        return new WatchTimeMetrics
        {
            Hours = knownPlays + estimatedPlays + activityPlays > 0 ? (knownSeconds + estimatedSeconds + activitySeconds) / 3600 : null,
            KnownHours = knownPlays > 0 ? knownSeconds / 3600 : null,
            EstimatedHours = estimatedPlays + activityPlays > 0 ? (estimatedSeconds + activitySeconds) / 3600 : null,
            EstimatedPlays = estimatedPlays + activityPlays,
            ActivityEstimatedHours = activityPlays > 0 ? activitySeconds / 3600 : null,
            ActivityEstimatedPlays = activityPlays,
            MissingDurationPlays = missingPlays,
            Source = Source(knownPlays, estimatedPlays, activityPlays)
        };
    }

    private static bool ValidRuntime(double? seconds) => seconds is > 0 && double.IsFinite(seconds.Value);

    private static string Source(int known, int runtime, int activity)
    {
        if (known + runtime + activity == 0)
        {
            return "Duration unavailable";
        }

        var parts = new List<string>();
        if (known > 0)
        {
            parts.Add("Measured sessions");
        }

        if (runtime > 0)
        {
            parts.Add("Runtime estimates (full viewing assumed)");
        }

        if (activity > 0)
        {
            parts.Add("Jellyfin playback activity estimates (elapsed time; includes pauses)");
        }

        return string.Join(" and ", parts);
    }
}
