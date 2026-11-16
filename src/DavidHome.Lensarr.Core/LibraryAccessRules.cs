using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Separates stable permission choices from temporary source availability.</summary>
public static class LibraryAccessRules
{
    /// <summary>Interprets legacy intent without mutating historical profiles or opt-out preferences.</summary>
    /// <param name="person">The canonical profile.</param>
    /// <returns>The explicit choice, or its conservative legacy equivalent.</returns>
    public static PersonLibraryAccess Choice(Person person) => person.LibraryAccess ?? new PersonLibraryAccess
    {
        Mode = person.LibraryAccessConfirmed && person.AllowedLibraryIds.Length == 0 ? LibraryAccessMode.Automatic : LibraryAccessMode.Manual,
        LibraryIds = person.LibraryAccessConfirmed ? person.AllowedLibraryIds.Where(id => id != "*").ToArray() : [],
        ReviewRequired = !person.LibraryAccessConfirmed,
        LegacyAllLibraries = person.LibraryAccessConfirmed && person.AllowedLibraryIds.Contains("*")
    };

    /// <summary>Checks read-time freshness without changing preferences, deadlines or durable capabilities.</summary>
    /// <param name="person">The canonical profile with derived grants.</param>
    /// <param name="library">A connection-qualified library.</param>
    /// <param name="now">The authoritative clock.</param>
    /// <returns>Whether this exact library is currently usable.</returns>
    public static bool Allows(Person person, string library, DateTimeOffset now) => !person.IsSystemIdentity &&
        person.LibraryAccessConfirmed && (person.LibraryGrants is null
            ? person.AllowedLibraryIds.Contains("*") || person.AllowedLibraryIds.Contains(library)
            : person.LibraryGrants.Any(grant => grant.LibraryId == library && (grant.ValidUntil is null || now < grant.ValidUntil)));

    /// <summary>Whether at least one derived grant is currently usable; legacy wildcard remains explicit.</summary>
    public static bool Available(Person person, DateTimeOffset now) => person.LibraryAccessConfirmed && !person.IsSystemIdentity &&
        (person.LibraryGrants is null ? person.AllowedLibraryIds.Length > 0 : person.LibraryGrants.Any(grant => grant.ValidUntil is null || now < grant.ValidUntil));

    /// <summary>Checks each frozen item's alternative permission scopes without changing its captured content.</summary>
    public static bool RequirementsAvailable(Person person, string[][] requirements, DateTimeOffset now) => person.LibraryGrants is null ||
        (requirements.Length > 0 ? requirements.All(alternatives => alternatives.Any(library => Allows(person, library, now)))
            : person.LibraryGrants.All(grant => grant.ValidUntil is null || now < grant.ValidUntil));

    internal static LibraryAccessStatus KnownStatus(AccountLibraryAccess access) => access.LastVerifiedStatus ?? access.Status;
    internal static LibraryAccessReason KnownReason(AccountLibraryAccess access) => access.LastVerifiedReason ?? access.Reason;

    internal static Person Reconcile(Person person, IEnumerable<ExternalUser> accounts, IReadOnlyDictionary<string, AccountLibraryAccess> evidence,
        IReadOnlyDictionary<string, Connection> connections, IEnumerable<LibraryCatalog> catalogs, DateTimeOffset now, TimeSpan freshness)
    {
        var choice = Choice(person);
        var linked = accounts.Where(account => account.PersonId == person.Id && !account.IsSystemIdentity &&
            connections.TryGetValue(account.ConnectionId, out var connection) && connection.Kind is ProviderKind.Plex or ProviderKind.Jellyfin &&
            !ProviderSystemIdentity.IsKnown(connection.Kind, account.ExternalId)).ToArray();
        var catalog = catalogs.ToDictionary(item => item.Id);
        var grants = new Dictionary<string, DateTimeOffset?>(StringComparer.Ordinal);
        var blockedConnections = new HashSet<string>(StringComparer.Ordinal);
        foreach (var account in linked)
        {
            var connection = connections[account.ConnectionId];
            if (!connection.Enabled)
            {
                blockedConnections.Add(connection.Id);
                continue;
            }
            if (!evidence.TryGetValue(account.Id, out var access) || access.ServerIdentity != connection.ServerIdentity ||
                !catalog.TryGetValue(connection.Id, out var libraries) || libraries.ServerIdentity != access.ServerIdentity)
            {
                continue;
            }
            if (KnownStatus(access) == LibraryAccessStatus.Denied || KnownReason(access) == LibraryAccessReason.ContentRestricted)
            {
                blockedConnections.Add(connection.Id);
            }
            if (access.VerifiedAt is null || KnownReason(access) == LibraryAccessReason.ContentRestricted || KnownStatus(access) == LibraryAccessStatus.Denied)
            {
                continue;
            }
            var until = access.VerifiedAt.Value.Add(freshness);
            foreach (var library in access.LibraryIds.Intersect(libraries.Libraries.Select(item => item.Id), StringComparer.Ordinal))
            {
                var key = connection.Id + ":" + library;
                if (!grants.TryGetValue(key, out var previous) || previous < until)
                {
                    grants[key] = until;
                }
            }
        }
        if (choice.Mode == LibraryAccessMode.Manual)
        {
            var requested = choice.LegacyAllLibraries ? catalog.Values.SelectMany(group => group.Libraries.Select(library => group.Id + ":" + library.Id)) : choice.LibraryIds;
            var manual = new Dictionary<string, DateTimeOffset?>(StringComparer.Ordinal);
            foreach (var key in requested)
            {
                var separator = key.IndexOf(':');
                var connectionId = separator > 0 ? key[..separator] : "";
                if (connections.TryGetValue(connectionId, out var connection) && connection.Enabled &&
                    (!blockedConnections.Contains(connectionId) || grants.TryGetValue(key, out var deadline) && now < deadline))
                {
                    // A verified account denying this library cannot be bypassed by manual selection.
                    var verified = linked.Where(account => account.ConnectionId == connectionId)
                        .Select(account => evidence.GetValueOrDefault(account.Id)).OfType<AccountLibraryAccess>()
                        .Where(access => KnownStatus(access) is LibraryAccessStatus.Verified or LibraryAccessStatus.Denied || KnownReason(access) == LibraryAccessReason.ContentRestricted).ToArray();
                    if (verified.Length == 0 || verified.Any(access => KnownStatus(access) == LibraryAccessStatus.Verified && access.LibraryIds.Contains(key[(separator + 1)..])))
                    {
                        manual[key] = null;
                    }
                }
            }
            grants = manual;
        }
        var keys = grants.Keys.Order(StringComparer.Ordinal).ToArray();
        // Unknown/stale observations retain prior known scopes; only explicit evidence or linkage changes remove scopes.
        var previousKeys = person.LibraryGrants?.Select(grant => grant.LibraryId).ToArray() ??
            person.AllowedLibraryIds.Where(id => id != "*").ToArray();
        var changedScopes = previousKeys.Except(keys, StringComparer.Ordinal).Any() || keys.Except(previousKeys, StringComparer.Ordinal).Any();
        var restrictedLegacyWildcard = person.LibraryGrants is null && choice.LegacyAllLibraries &&
            catalog.Values.SelectMany(group => group.Libraries.Select(library => group.Id + ":" + library.Id)).Except(keys, StringComparer.Ordinal).Any();
        return person with
        {
            LibraryAccess = choice,
            AllowedLibraryIds = choice.Mode == LibraryAccessMode.Manual && choice.LegacyAllLibraries ? ["*"] : keys,
            LibraryAccessConfirmed = !person.IsSystemIdentity && keys.Length > 0,
            LibraryGrants = keys.Select(key => new EffectiveLibraryGrant(key, grants[key])).ToArray(),
            LibraryAccessInvalidatedAt = restrictedLegacyWildcard || changedScopes && (person.LibraryGrants is not null || previousKeys.Length > 0) ? now : person.LibraryAccessInvalidatedAt
        };
    }
}
