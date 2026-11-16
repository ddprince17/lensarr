using System.Text.Json;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Reconciles permission metadata within the caller's existing account-change transaction ownership.</summary>
internal static class LibraryAccessReconciliation
{
    internal static async Task AppendAsync(IReportingStore store, List<StoredChange> changes, DateTimeOffset now,
        TimeSpan freshness, CancellationToken ct)
    {
        var people = (await store.ReadAllAsync<Person>(ct).ConfigureAwait(false)).ToDictionary(person => person.Id);
        var accounts = (await store.ReadAllAsync<ExternalUser>(ct).ConfigureAwait(false)).ToDictionary(account => account.Id);
        var connections = (await store.ReadAllAsync<Connection>(ct).ConfigureAwait(false)).ToDictionary(connection => connection.Id);
        var evidence = (await store.ReadAllAsync<AccountLibraryAccess>(ct).ConfigureAwait(false)).ToDictionary(access => access.Id);
        var catalogs = (await store.ReadAllAsync<LibraryCatalog>(ct).ConfigureAwait(false)).ToDictionary(catalog => catalog.Id);
        var affected = new HashSet<string>(StringComparer.Ordinal);
        var sourceIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var change in changes.ToArray())
        {
            switch (change.Type)
            {
                case nameof(Person):
                    affected.Add(change.Id);
                    Apply(people, change);
                    break;
                case nameof(ExternalUser):
                    if (accounts.TryGetValue(change.Id, out var previous))
                    {
                        affected.Add(previous.PersonId);
                    }
                    Apply(accounts, change);
                    if (accounts.TryGetValue(change.Id, out var current))
                    {
                        affected.Add(current.PersonId);
                    }
                    break;
                case nameof(AccountLibraryAccess):
                    Apply(evidence, change);
                    if (accounts.TryGetValue(change.Id, out var account))
                    {
                        affected.Add(account.PersonId);
                    }
                    break;
                case nameof(Connection):
                    Apply(connections, change);
                    sourceIds.Add(change.Id);
                    break;
                case nameof(LibraryCatalog):
                    Apply(catalogs, change);
                    sourceIds.Add(change.Id);
                    break;
            }
        }
        foreach (var account in accounts.Values)
        {
            var canonical = Identity.PersonId(account.PersonId, people);
            if (sourceIds.Contains(account.ConnectionId))
            {
                affected.Add(canonical);
            }
            if (account.PersonId != canonical)
            {
                account.PersonId = canonical;
            }
        }
        var byPerson = accounts.Values.GroupBy(account => account.PersonId).ToDictionary(group => group.Key, group => group.ToArray());
        foreach (var id in affected.Select(id => Identity.PersonId(id, people)).Distinct(StringComparer.Ordinal))
        {
            if (!people.TryGetValue(id, out var person) || person.MergedIntoId is not null)
            {
                continue;
            }
            // Do not reinterpret untouched legacy profiles before a permission source exists or access is explicitly edited.
            if (person.LibraryAccess is null && !byPerson.GetValueOrDefault(id, []).Any(account => evidence.ContainsKey(account.Id)))
            {
                continue;
            }
            var updated = LibraryAccessRules.Reconcile(person, byPerson.GetValueOrDefault(id, []), evidence, connections, catalogs.Values, now, freshness);
            if (ModelJson.Change(person).Json != ModelJson.Change(updated).Json)
            {
                changes.Add(ModelJson.Change(updated));
            }
        }
    }

    private static void Apply<T>(Dictionary<string, T> values, StoredChange change) where T : Entity
    {
        if (change.Json is null)
        {
            values.Remove(change.Id);
        }
        else
        {
            values[change.Id] = JsonSerializer.Deserialize<T>(change.Json, ModelJson.Options)!;
        }
    }
}
