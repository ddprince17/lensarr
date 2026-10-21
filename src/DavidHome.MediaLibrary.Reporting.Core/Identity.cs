using System.Security.Cryptography;
using System.Text;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Core;

/// <summary>Stable document keys, canonical-person resolution and logical catalog reconciliation.</summary>
public static class Identity
{
    /// <summary>Hashes ordered identity components into a stable application document key.</summary>
    /// <param name="parts">Ordered, connection-scoped identity components, separated before hashing.</param>
    /// <returns>A lowercase SHA-256 key that retains component boundaries.</returns>
    public static string For(params string[] parts) => Convert.ToHexStringLower(
        SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\0', parts))));

    /// <summary>Follows reviewed person merge links while guarding against cycles.</summary>
    /// <param name="personId">The person identifier to resolve through reviewed canonical merge links.</param>
    /// <param name="people">All person documents indexed by stable identifier.</param>
    /// <returns>The resolved canonical person identifier, or the last reachable identifier.</returns>
    public static string PersonId(string personId, IReadOnlyDictionary<string, Person> people)
    {
        var visited = new HashSet<string>();
        while (visited.Add(personId) && people.TryGetValue(personId, out var person) && person.MergedIntoId is not null)
        {
            personId = person.MergedIntoId;
        }
        return personId;
    }

    /// <summary>Groups movies and series by typed provider identities while preserving prior keys and aliases.</summary>
    /// <param name="items">Provider catalog source items to reconcile by type and external identity.</param>
    /// <param name="existing">Existing logical identities whose keys and aliases must survive reconciliation.</param>
    /// <param name="now">The current evaluation or observation timestamp.</param>
    /// <returns>Stable logical identities for root catalog items; episode data remains provider-scoped.</returns>
    public static ContentIdentity[] Reconcile(SourceItem[] items, ContentIdentity[] existing, DateTimeOffset now)
    {
        var titles = items.Where(x => x.Kind != MediaKind.Episode).ToArray();
        var parents = titles.ToDictionary(x => x.Id, x => x.Id);
        string Root(string id)
        {
            while (parents[id] != id)
            {
                id = parents[id] = parents[parents[id]];
            }
            return id;
        }
        var byProviderId = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // Preserve previously reviewed matches if a provider temporarily loses its IDs.
        foreach (var identity in existing)
        {
            var members = identity.SourceItemIds.Where(parents.ContainsKey).ToArray();
            foreach (var member in members.Skip(1))
            {
                parents[Root(member)] = Root(members[0]);
            }
        }
        foreach (var item in titles)
        {
            foreach (var id in item.ProviderIds.Where(x => !string.IsNullOrWhiteSpace(x.Value)))
            {
                var key = $"{item.Kind}:{id.Key.ToLowerInvariant()}:{id.Value}";
                if (byProviderId.TryGetValue(key, out var other))
                {
                    parents[Root(item.Id)] = Root(other);
                }
                else
                {
                    byProviderId[key] = item.Id;
                }
            }
        }
        return
        [
            .. titles.GroupBy(x => Root(x.Id)).Select(group =>
            {
                var sourceIds = group.Select(x => x.Id).Order().ToArray();
                var previous = existing.Where(x => x.SourceItemIds.Intersect(sourceIds).Any())
                    .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).ToArray();
                return new ContentIdentity
                {
                    Id = previous.FirstOrDefault()?.Id ?? For("content", sourceIds[0]),
                    Kind = group.First().Kind,
                    SourceItemIds = sourceIds,
                    Aliases = [.. previous.SelectMany(x => x.Aliases.Append(x.Id)).Distinct()],
                    CreatedAt = previous.FirstOrDefault()?.CreatedAt ?? now
                };
            })
        ];
    }
}
