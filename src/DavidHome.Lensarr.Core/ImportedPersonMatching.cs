using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Matches unique verified emails across providers while preserving reviewed identity decisions.</summary>
public sealed class ImportedPersonMatching
{
    private readonly Dictionary<string, Connection> connections;
    private readonly Dictionary<string, List<ExternalUser>> groups = [];
    private readonly IReadOnlyDictionary<string, Person> people;
    private readonly HashSet<(string Connection, string Email)> ambiguous = [];
    private readonly PersonDuplicateDecision[] decisions;

    /// <summary>Indexes imported accounts once for this provider snapshot.</summary>
    /// <param name="connections">Configured provider relationships and server identities.</param>
    /// <param name="users">Previously imported accounts.</param>
    /// <param name="people">Current profiles and retained merge aliases.</param>
    /// <param name="incoming">Incoming identities, used to reject emails shared by several accounts on one platform.</param>
    /// <param name="decisions">Administrator decisions that must survive further imports.</param>
    public ImportedPersonMatching(IEnumerable<Connection> connections, IEnumerable<ExternalUser> users, IReadOnlyDictionary<string, Person> people,
        IEnumerable<ExternalUser> incoming, PersonDuplicateDecision[] decisions)
    {
        this.connections = connections.ToDictionary(connection => connection.Id);
        this.people = people;
        this.decisions = decisions;
        var existing = users.ToArray();
        foreach (var group in existing.Concat(incoming).Where(user => !user.IsManaged && user.IdentityResolved && !SystemIdentityProfiles.IsKnown(user, this.connections))
            .GroupBy(user => (user.ConnectionId, Email: PersonEmail.Normalize(user.Email)))
            .Where(group => group.Key.Email is not null && group.Select(AccountKey).Distinct().Count() > 1))
        {
            ambiguous.Add((group.Key.ConnectionId, group.Key.Email!));
        }
        foreach (var user in existing)
        {
            Add(user);
        }
    }

    /// <summary>Finds a unique existing profile for a newly encountered account on any platform.</summary>
    /// <param name="user">The enriched incoming account.</param>
    /// <returns>The existing canonical person, or null when matching needs review.</returns>
    public string? Match(ExternalUser user)
    {
        if (Key(user) is not { } key || ambiguous.Contains((user.ConnectionId, key)) ||
            !groups.TryGetValue(key, out var members) || user.PersonLinkOverridden || members.Any(member => member.PersonLinkOverridden) ||
            decisions.Any(decision => PersonEmail.Normalize(decision.Email) == key))
        {
            return null;
        }
        var peers = members.Where(member => member.ConnectionId != user.ConnectionId).ToArray();
        var ids = peers.Where(member => !string.IsNullOrWhiteSpace(member.PersonId)).Select(member => Identity.PersonId(member.PersonId, people)).Distinct().ToArray();
        return ids.Length == 1 ? ids[0] : null;
    }

    /// <summary>Repairs retained duplicates after every connection in the batch has finished importing.</summary>
    /// <param name="users">The complete account metadata after applying this snapshot.</param>
    /// <param name="profiles">Mutable current profiles and retained aliases.</param>
    /// <param name="decisions">Reviewed requests to keep matching profiles separate.</param>
    /// <param name="changes">The snapshot transaction receiving aliases, account updates and audit entries.</param>
    /// <param name="actor">The import requester recorded in the audit trail.</param>
    public void Reconcile(IEnumerable<ExternalUser> users, Dictionary<string, Person> profiles,
        PersonDuplicateDecision[] decisions, List<StoredChange> changes, string actor)
    {
        groups.Clear();
        var all = users.ToArray();
        foreach (var user in all)
        {
            Add(user);
        }
        foreach (var (key, members) in groups)
        {
            var ids = members.Select(member => Identity.PersonId(member.PersonId, profiles)).Distinct().ToArray();
            if (ids.Length < 2 || members.Select(member => member.ConnectionId).Distinct().Count() < 2 ||
                members.Any(member => member.PersonLinkOverridden) ||
                members.Any(member => ambiguous.Contains((member.ConnectionId, key))) ||
                decisions.Any(decision => ids.Contains(Identity.PersonId(decision.FirstPersonId, profiles)) &&
                    ids.Contains(Identity.PersonId(decision.SecondPersonId, profiles))))
            {
                continue;
            }
            var candidates = ids.Where(profiles.ContainsKey).Select(id => profiles[id]).ToArray();
            if (candidates.Length != ids.Length)
            {
                continue;
            }
            var target = candidates.OrderByDescending(person => person.LibraryAccessConfirmed || person.ReportEnabled)
                .ThenByDescending(person => person.NameOverridden || person.EmailOverridden)
                .ThenByDescending(person => members.Any(member => Identity.PersonId(member.PersonId, profiles) == person.Id &&
                    connections[member.ConnectionId].Kind == ProviderKind.Plex)).ThenBy(person => person.Id, StringComparer.Ordinal).First();
            foreach (var source in candidates.Where(person => person.Id != target.Id))
            {
                var merged = source with { MergedIntoId = target.Id };
                profiles[source.Id] = merged;
                changes.Add(ModelJson.Change(merged));
                changes.Add(ModelJson.Change(new AuditEntry { At = DateTimeOffset.UtcNow, Actor = actor, Action = "person.auto-merged", Detail = source.Name + " → " + target.Name + " (matching imported email across connections)" }));
            }
        }
        foreach (var user in all)
        {
            var canonical = Identity.PersonId(user.PersonId, profiles);
            if (canonical != user.PersonId)
            {
                user.PersonId = canonical;
                changes.Add(ModelJson.Change(user));
            }
        }
    }

    private void Add(ExternalUser user)
    {
        if (Key(user) is { } key)
        {
            if (!groups.TryGetValue(key, out var members))
            {
                groups[key] = members = [];
            }
            members.Add(user);
        }
    }

    private string? Key(ExternalUser user)
    {
        if (!user.IdentityResolved || user.IsManaged || PersonEmail.Normalize(user.Email) is not { } email ||
            !connections.TryGetValue(user.ConnectionId, out var connection) || !connection.Enabled || ProviderSystemIdentity.IsKnown(connection.Kind, user.ExternalId) ||
            people.TryGetValue(Identity.PersonId(user.PersonId, people), out var person) && person.IsSystemIdentity)
        {
            return null;
        }
        return email;
    }

    private static string AccountKey(ExternalUser user) => user.ProviderAccountId ?? user.MediaServerUserId ?? user.ExternalId;
}
