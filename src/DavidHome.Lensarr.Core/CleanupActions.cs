using System.Security.Cryptography;
using System.Text.Json;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Describes the exact configured operations used both by final review and execution.</summary>
public static class CleanupActions
{
    /// <summary>Binds the complete captured eligibility and exact operation manifest.</summary>
    /// <param name="items">Every frozen target in stable captured order.</param>
    /// <returns>The immutable review manifest digest.</returns>
    public static string ReviewStamp(IEnumerable<CleanupReviewItem> items) => Hash(items.Select(item => new
    {
        item.ItemKey,
        item.Fingerprint,
        item.Eligible,
        item.Reasons,
        Actions = Stamp(item.Actions)
    }));

    /// <summary>Builds deduplicated source operations and reports missing or disabled destinations.</summary>
    public static CleanupAction[] Build(CatalogTitle title, LibrarySnapshot snapshot, List<string> reasons)
    {
        var connections = snapshot.Connections.ToDictionary(connection => connection.Id);
        var sets = TitleAssetIdentity.SourceSets(title, connections);
        var owners = title.Sources.GroupBy(source => string.Join('|', sets[source.Id].Order()))
            .Select(group => group.First()).OrderBy(source => source.Id);
        var actions = new List<CleanupAction>();
        var monitoring = new HashSet<(string Connection, string Parent)>();
        foreach (var owner in owners)
        {
            var source = connections[owner.ConnectionId];
            if (!source.Enabled || !source.DeletionEnabled)
            {
                reasons.Add("Enable this source and explicitly allow deletion in Settings: " + source.Name);
            }
            if (source.UnmonitorBeforeDelete)
            {
                var kind = title.Kind == MediaKind.Movie ? ProviderKind.Radarr : ProviderKind.Sonarr;
                var managers = snapshot.Connections.Where(connection => connection.Enabled && connection.Kind == kind &&
                    connection.MediaServerConnectionId == source.Id).ToArray();
                if (managers.Length != 1)
                {
                    reasons.Add("Configure exactly one enabled associated " + kind + " connection for " + source.Name + ".");
                }
                else
                {
                    if (title.ScopeKind == CleanupScopeKind.WholeTitle)
                    {
                        actions.Add(Action("unmonitor", managers[0], owner));
                    }
                    else if (monitoring.Add((source.Id, owner.SeriesExternalId ?? "")))
                    {
                        var parent = title.ParentSources.Single(root => root.ConnectionId == owner.ConnectionId && root.ExternalId == owner.SeriesExternalId);
                        actions.Add(Action("unmonitor", managers[0], owner) with
                        {
                            ParentSourceItemId = parent.Id,
                            AffectedSourceItemIds = title.Leaves.Where(leaf => leaf.ConnectionId == owner.ConnectionId && leaf.SeriesExternalId == owner.SeriesExternalId)
                                .Select(leaf => leaf.Id).Order().ToArray()
                        });
                    }
                }
            }
            var affected = title.Leaves.Where(leaf => leaf.ConnectionId == owner.ConnectionId &&
                (owner.Kind == MediaKind.Series ? leaf.SeriesExternalId == owner.ExternalId :
                    leaf.Files.Any(file => owner.Files.Any(own => AssetIdentity.Normalize(own.Path) == AssetIdentity.Normalize(file.Path)))))
                .Select(leaf => leaf.Id).Append(owner.Id).Distinct().Order().ToArray();
            actions.Add(Action("delete", source, owner) with
            {
                AffectedSourceItemIds = affected,
                Files = title.Leaves.Where(leaf => affected.Contains(leaf.Id)).SelectMany(leaf => leaf.Files).Distinct().OrderBy(file => file.Path).ToArray()
            });
        }
        return [.. actions];
    }

    /// <summary>Hashes operation identities and private configuration without retaining their raw values.</summary>
    public static string Stamp(IEnumerable<CleanupAction> actions) => Hash(actions.Select(action => new
    {
        action.Kind,
        action.ConnectionId,
        action.Provider,
        action.SourceItemId,
        action.AffectedSourceItemIds,
        action.Files,
        action.ParentSourceItemId,
        action.EpisodeMonitoring,
        action.ConfigurationStamp
    }));

    /// <summary>Creates a stable digest of a serializable review value.</summary>
    public static string Hash<T>(T value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value, ModelJson.Options)));

    private static CleanupAction Action(string kind, Connection connection, SourceItem owner) => new()
    {
        Kind = kind,
        ConnectionId = connection.Id,
        ConnectionName = connection.Name,
        Provider = connection.Kind,
        SourceItemId = owner.Id,
        ConfigurationStamp = Hash(new
        {
            connection.BaseUrl,
            connection.ServerIdentity,
            connection.SecretCiphertext,
            connection.Kind,
            connection.Enabled,
            connection.DeletionEnabled,
            connection.UnmonitorBeforeDelete,
            connection.MediaServerConnectionId,
            connection.StorageRoots,
            connection.SharedMediaGroupId
        })
    };
}
