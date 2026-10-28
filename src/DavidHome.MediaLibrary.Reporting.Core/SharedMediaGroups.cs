using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Core;

/// <summary>Plans symmetric, removable shared-media groups without changing provider or account associations.</summary>
public static class SharedMediaGroups
{
    /// <summary>Updates the selected connection's exact sharing membership and preserves remaining groups.</summary>
    /// <param name="current">The validated connection settings to save.</param>
    /// <param name="requested">Other media-server connections explicitly selected for this group; null preserves membership.</param>
    /// <param name="connections">All currently configured connections, including disabled servers.</param>
    /// <returns>The current connection and changed peer documents, ready for one atomic transaction.</returns>
    public static Connection[] Update(Connection current, string[]? requested, Connection[] connections)
    {
        if (requested is null)
        {
            return [current];
        }
        if (requested.Any(string.IsNullOrWhiteSpace))
        {
            throw new ReportingException("Select existing media-server connections to share files with.");
        }
        var peers = requested.ToHashSet(StringComparer.Ordinal);
        var all = connections.ToDictionary(connection => connection.Id);
        all[current.Id] = current;
        if (peers.Contains(current.Id) || peers.Any(id => !all.TryGetValue(id, out var peer) || !IsMediaServer(peer)) ||
            peers.Count > 0 && !IsMediaServer(current))
        {
            throw new ReportingException("Select other Plex or Jellyfin connections that share these media files.");
        }
        var desired = peers.Append(current.Id).ToHashSet(StringComparer.Ordinal);
        var affected = all.Values.Where(connection => desired.Contains(connection.Id) && connection.SharedMediaGroupId is not null)
            .Select(connection => connection.SharedMediaGroupId!).ToHashSet(StringComparer.Ordinal);
        var changes = new Dictionary<string, Connection>();
        foreach (var group in all.Values.Where(connection => connection.SharedMediaGroupId is not null && affected.Contains(connection.SharedMediaGroupId))
            .GroupBy(connection => connection.SharedMediaGroupId))
        {
            var remaining = group.Where(connection => !desired.Contains(connection.Id)).Select(connection => connection.Id).ToArray();
            var groupId = GroupId(remaining);
            foreach (var id in remaining)
            {
                if (all[id].SharedMediaGroupId != groupId)
                {
                    changes[id] = all[id] with { SharedMediaGroupId = groupId };
                }
            }
        }
        var joined = GroupId(desired);
        foreach (var id in desired)
        {
            if (id == current.Id || all[id].SharedMediaGroupId != joined)
            {
                changes[id] = all[id] with { SharedMediaGroupId = joined };
            }
        }
        return [.. changes.Values.OrderBy(connection => connection.Id, StringComparer.Ordinal)];
    }

    private static bool IsMediaServer(Connection connection) => connection.Kind is ProviderKind.Plex or ProviderKind.Jellyfin;

    private static string? GroupId(IEnumerable<string> ids)
    {
        var ordered = ids.Order(StringComparer.Ordinal).ToArray();
        return ordered.Length < 2 ? null : Identity.For(["shared-media", .. ordered]);
    }
}
