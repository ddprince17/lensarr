using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Core;

/// <summary>Calculates session hours and optional full-runtime estimates after playback-source precedence has been applied.</summary>
public sealed class SessionWatchTimeCalculator
{
    private readonly Dictionary<string, Connection> connections;
    private readonly Dictionary<string, SourceItem> sources;

    /// <summary>Indexes the provider configuration and exact movie/episode catalog identities once for repeated calculations.</summary>
    /// <param name="snapshot">The coherent catalog and provider settings used for duration reporting.</param>
    public SessionWatchTimeCalculator(LibrarySnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        connections = snapshot.Connections.Where(connection => connection.Enabled).ToDictionary(connection => connection.Id);
        sources = snapshot.Sources.ToDictionary(source => Identity.For(source.ConnectionId, source.ExternalId));
    }

    /// <summary>Retains valid measured seconds and estimates only eligible native Plex plays with a known exact content runtime.</summary>
    /// <param name="selected">Deduplicated playback records already restricted to the requested period, person and title.</param>
    /// <returns>Known and estimated hours with their source and coverage, without changing any playback evidence.</returns>
    public WatchTimeMetrics Calculate(IEnumerable<PlayEvent> selected)
    {
        ArgumentNullException.ThrowIfNull(selected);
        double knownSeconds = 0, estimatedSeconds = 0;
        var knownPlays = 0;
        var estimatedPlays = 0;
        var missingPlays = 0;
        foreach (var play in selected)
        {
            if (!connections.ContainsKey(play.ConnectionId) || !connections.TryGetValue(play.MediaServerConnectionId, out var server))
            {
                continue;
            }
            sources.TryGetValue(Identity.For(server.Id, play.ExternalItemId), out var source);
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
            // Runtime belongs to this exact movie/episode. A series runtime or another server's copy is never substituted.
            var runtime = ValidRuntime(play.RuntimeSeconds) ? play.RuntimeSeconds : source?.RuntimeSeconds;
            if (play.ActiveSeconds is null && play.Evidence == EvidenceKind.NativeHistory && play.ConnectionId == server.Id &&
                server.Kind == ProviderKind.Plex && server.EstimateWatchTime && source?.Kind != MediaKind.Series && ValidRuntime(runtime))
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
            Hours = knownPlays + estimatedPlays > 0 ? (knownSeconds + estimatedSeconds) / 3600 : null,
            KnownHours = knownPlays > 0 ? knownSeconds / 3600 : null,
            EstimatedHours = estimatedPlays > 0 ? estimatedSeconds / 3600 : null,
            EstimatedPlays = estimatedPlays,
            MissingDurationPlays = missingPlays,
            Source = (knownPlays > 0, estimatedPlays > 0) switch
            {
                (true, true) => "Measured sessions and runtime estimates",
                (true, false) => "Measured sessions",
                (false, true) => "Runtime estimates (full viewing assumed)",
                _ => "Duration unavailable"
            }
        };
    }

    private static bool ValidRuntime(double? seconds) => seconds is > 0 && double.IsFinite(seconds.Value);
}
