using System.Security.Cryptography;
using System.Text.Json;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Describes the exact configured operations used both by final review and execution.</summary>
public static class CleanupActions
{
    /// <summary>Builds deduplicated source operations and reports missing or disabled destinations.</summary>
    public static CleanupAction[] Build(CatalogTitle title, LibrarySnapshot snapshot, List<string> reasons)
    {
        var connections = snapshot.Connections.ToDictionary(connection => connection.Id);
        var sets = TitleAssetIdentity.SourceSets(title, connections);
        var owners = title.Sources.GroupBy(source => string.Join('|', sets[source.Id].Order()))
            .Select(group => group.First()).OrderBy(source => source.Id);
        var actions = new List<CleanupAction>();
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
                    actions.Add(Action("unmonitor", managers[0], owner));
                }
            }
            actions.Add(Action("delete", source, owner));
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
