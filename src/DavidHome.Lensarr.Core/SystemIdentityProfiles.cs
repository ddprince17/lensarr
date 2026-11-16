using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Retains system-account provenance while removing its authority to identify a person.</summary>
internal static class SystemIdentityProfiles
{
    internal static bool IsKnown(ExternalUser account, IReadOnlyDictionary<string, Connection> connections) =>
        connections.TryGetValue(account.ConnectionId, out var connection) && ProviderSystemIdentity.IsKnown(connection.Kind, account.ExternalId);

    internal static Dictionary<string, Person> Classify(IEnumerable<Connection> connections, IEnumerable<ExternalUser> accounts,
        IEnumerable<Person> profiles)
    {
        var providers = connections.ToDictionary(connection => connection.Id);
        var users = accounts.ToDictionary(account => account.Id);
        var people = profiles.ToDictionary(person => person.Id);
        var changes = new List<StoredChange>();
        Normalize(providers, users, people, changes);
        Reclassify(providers, users.Values, people, changes);
        return people;
    }

    internal static void Normalize(IReadOnlyDictionary<string, Connection> connections, Dictionary<string, ExternalUser> accounts,
        IReadOnlyDictionary<string, Person> people, List<StoredChange> changes)
    {
        foreach (var account in accounts.Values.Where(account => IsKnown(account, connections)).ToArray())
        {
            var retained = account.SystemProfileId;
            if (string.IsNullOrWhiteSpace(retained))
            {
                retained = account.PersonId;
            }
            if (string.IsNullOrWhiteSpace(retained))
            {
                var original = Identity.For("person", account.Id);
                retained = people.ContainsKey(original) ? original : null;
            }
            var normalized = account with
            {
                IsSystemIdentity = true,
                IdentityResolved = false,
                SystemProfileId = retained,
                PersonId = ""
            };
            accounts[account.Id] = normalized;
            if (account != normalized)
            {
                changes.Add(ModelJson.Change(normalized));
            }
        }
    }

    internal static void Reclassify(IReadOnlyDictionary<string, Connection> connections, IEnumerable<ExternalUser> accounts,
        Dictionary<string, Person> people, List<StoredChange> changes, DateTimeOffset? invalidatedAt = null)
    {
        var systemRoots = new HashSet<string>();
        var realRoots = new HashSet<string>();
        foreach (var account in accounts)
        {
            if (IsKnown(account, connections))
            {
                var original = account.SystemProfileId ?? account.PersonId;
                if (!string.IsNullOrWhiteSpace(original))
                {
                    systemRoots.Add(Identity.PersonId(original, people));
                }
            }
            else if (!string.IsNullOrWhiteSpace(account.PersonId))
            {
                realRoots.Add(Identity.PersonId(account.PersonId, people));
            }
        }
        var candidates = systemRoots.Concat(people.Values.Where(person => person.IsSystemIdentity)
            .Select(person => Identity.PersonId(person.Id, people))).Distinct().ToArray();
        foreach (var id in candidates)
        {
            if (!people.TryGetValue(id, out var person))
            {
                continue;
            }
            var systemOnly = !realRoots.Contains(id) && (systemRoots.Contains(id) || person.IsSystemIdentity);
            if (person.IsSystemIdentity != systemOnly)
            {
                var updated = person with
                {
                    IsSystemIdentity = systemOnly,
                    SystemIdentityInvalidatedAt = systemOnly ? invalidatedAt ?? DateTimeOffset.UtcNow : person.SystemIdentityInvalidatedAt
                };
                people[id] = updated;
                changes.Add(ModelJson.Change(updated));
            }
        }
    }
}
