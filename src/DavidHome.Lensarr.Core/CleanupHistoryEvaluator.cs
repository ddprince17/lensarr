using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Separates required media-server health from optional playback history and coverage information.</summary>
/// <param name="connections">Media servers and optional playback sources from the same snapshot.</param>
/// <param name="settings">Current synchronization cadence.</param>
/// <param name="now">The policy evaluation time.</param>
public sealed class CleanupHistoryEvaluator(Connection[] connections, AppSettings settings, DateTimeOffset now)
{
    private readonly Dictionary<string, Connection> _connections = connections.ToDictionary(connection => connection.Id);
    private readonly Dictionary<string, Connection[]> _optionalHistory = connections
        .Where(connection => connection.Enabled && connection.Kind == ProviderKind.Tautulli && connection.MediaServerConnectionId is not null)
        .GroupBy(connection => connection.MediaServerConnectionId!)
        .ToDictionary(group => group.Key, group => group.ToArray());
    private readonly DateTimeOffset _freshAfter = now.AddMinutes(-Math.Max(settings.SyncMinutes * 2, 120));

    /// <summary>Evaluates source freshness and retained history coverage for a selection.</summary>
    /// <param name="item">The selected title or finite TV scope.</param>
    /// <param name="needed">The earliest required observation date.</param>
    /// <returns>Mandatory server checks and informational coverage warnings.</returns>
    public (string[] Reasons, string[] Warnings) Evaluate(CatalogTitle item, DateTimeOffset needed)
    {
        var reasons = new List<string>();
        var warnings = new List<string>();
        foreach (var id in item.Sources.Select(source => source.ConnectionId).Distinct())
        {
            var server = _connections[id];
            if (!IsHealthy(server))
            {
                reasons.Add(server.Error is not null
                    ? $"Media server {server.Name} has a sync failure; resolve it in Sync status before cleanup"
                    : $"Media server {server.Name} needs a recent successful sync before cleanup");
            }
            var optional = _optionalHistory.GetValueOrDefault(id, []);
            foreach (var history in optional.Where(history => !IsHealthy(history)))
            {
                warnings.Add($"Optional history connection {history.Name} needs a successful sync; available imported history is used");
            }
            var evidence = optional.Prepend(server).Where(IsHealthy);
            if (!evidence.Any(connection => connection.HistoryReliableSince <= needed))
            {
                warnings.Add($"History coverage is unconfirmed for {server.Name} across this inactivity window; eligibility uses imported playback history");
            }
        }
        return ([.. reasons], [.. warnings]);
    }

    private bool IsHealthy(Connection connection) => connection.Enabled && connection.Error is null &&
        connection.LastSuccessfulSync is DateTimeOffset completed && completed >= _freshAfter;
}
