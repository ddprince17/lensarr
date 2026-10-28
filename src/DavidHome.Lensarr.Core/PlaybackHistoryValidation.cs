using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

internal static class PlaybackHistoryValidation
{
    internal static async Task<ConnectorSnapshot> ApplyAsync(IReportingStore store, Connection connection,
        ConnectorSnapshot snapshot, List<StoredChange> changes, CancellationToken ct)
    {
        if (connection.Kind is not (ProviderKind.Plex or ProviderKind.Tautulli))
        {
            return snapshot;
        }

        var serverId = connection.Kind == ProviderKind.Plex ? connection.Id : connection.MediaServerConnectionId;
        var historyConnections = (await store.ReadAllAsync<Connection>(ct).ConfigureAwait(false))
            .Where(candidate => candidate.Kind == ProviderKind.Tautulli && candidate.MediaServerConnectionId == serverId)
            .Select(candidate => candidate.Id).ToHashSet();
        if (historyConnections.Count == 0)
        {
            return snapshot;
        }

        var sources = (await store.ReadAllAsync<SourceItem>(ct).ConfigureAwait(false))
            .Where(source => source.ConnectionId == serverId).ToDictionary(source => source.ExternalId);
        foreach (var source in snapshot.Items.Where(source => source.ConnectionId == serverId))
        {
            sources[source.ExternalId] = source;
        }

        // Revalidate retained records too: an incremental history response need not contain
        // the old session whose rating key was reused by the latest Plex catalog.
        var records = (await store.ReadAllAsync<PlayEvent>(ct).ConfigureAwait(false))
            .Where(play => play.MediaServerConnectionId == serverId && historyConnections.Contains(play.ConnectionId)).ToDictionary(play => play.Id);
        foreach (var play in snapshot.Events.Where(play => play.MediaServerConnectionId == serverId && historyConnections.Contains(play.ConnectionId)))
        {
            records[play.Id] = play;
        }

        var imported = snapshot.Events.Select(play => play.Id).ToHashSet();
        var excluded = 0;
        foreach (var (id, play) in records.ToArray())
        {
            var mismatch = !PlaybackContentMatcher.Matches(play.ContentIdentity, sources.GetValueOrDefault(play.ExternalItemId));
            if (mismatch)
            {
                excluded++;
            }

            if (play.ContentIdentityMismatch != mismatch)
            {
                var validated = play with { ContentIdentityMismatch = mismatch };
                records[id] = validated;
                if (!imported.Contains(id))
                {
                    changes.Add(ModelJson.Change(validated));
                }
            }
        }

        return snapshot with
        {
            Events = [.. snapshot.Events.Select(play => records.GetValueOrDefault(play.Id, play))],
            Warnings = excluded == 0 ? snapshot.Warnings :
                [.. snapshot.Warnings, $"{excluded} playback history records could not be verified against catalog content and are excluded from reports."]
        };
    }
}
