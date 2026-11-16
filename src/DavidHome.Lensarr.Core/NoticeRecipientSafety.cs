using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Keeps captured notice obligations blocking when a provider placeholder loses personal attribution.</summary>
internal static class NoticeRecipientSafety
{
    internal static async Task<Dictionary<string, Person>> PeopleAsync(IReportingStore store, CancellationToken ct)
    {
        var people = await store.ReadAllAsync<Person>(ct).ConfigureAwait(false);
        var accounts = await store.ReadAllAsync<ExternalUser>(ct).ConfigureAwait(false);
        var connections = await store.ReadAllAsync<Connection>(ct).ConfigureAwait(false);
        return SystemIdentityProfiles.Classify(connections, accounts, people);
    }

    internal static bool RequiresReview(CleanupBatch batch, IReadOnlyDictionary<string, Person> people) =>
        batch.NoticeRecipientIds.Any(id => RequiresReview(batch, id, people));

    internal static bool RequiresReview(CleanupBatch batch, string id, IReadOnlyDictionary<string, Person> people)
    {
        bool Invalid(Person person) => person.LibraryAccessInvalidatedAt is { } accessChanged &&
            (batch.NoticesStartedAt is null || accessChanged >= batch.NoticesStartedAt) || person.IsSystemIdentity ||
            person.SystemIdentityInvalidatedAt is { } invalidated &&
            (batch.NoticesStartedAt is null || invalidated >= batch.NoticesStartedAt);
        if (people.TryGetValue(id, out var original) && Invalid(original))
        {
            return true;
        }
        return people.TryGetValue(Identity.PersonId(id, people), out var canonical) && Invalid(canonical);
    }

    internal static bool TemporarilyUnavailable(string id, IReadOnlyDictionary<string, Person> people, DateTimeOffset now, CleanupBatch? batch = null)
    {
        if (!people.TryGetValue(Identity.PersonId(id, people), out var person) || person.LibraryGrants is null)
        {
            return false;
        }
        if (batch is null || batch.Targets.Any(target => target.LibraryIds.Length == 0))
        {
            return !LibraryAccessRules.RequirementsAvailable(person, [], now);
        }
        return batch.Targets.Any(target => target.LibraryIds.Any(library => person.AllowedLibraryIds.Contains(library)) &&
            !target.LibraryIds.Any(library => LibraryAccessRules.Allows(person, library, now)));
    }

    internal static async Task EnsureAsync(IReportingStore store, CleanupBatch batch, CancellationToken ct, DateTimeOffset? now = null)
    {
        if (batch.NoticeRecipientIds.Length == 0)
        {
            return;
        }
        var people = await PeopleAsync(store, ct).ConfigureAwait(false);
        if (batch.NoticeRecipientIds.Any(id => TemporarilyUnavailable(id, people, now ?? DateTimeOffset.UtcNow, batch)))
        {
            throw new ReportingException("Captured recipient permissions need a fresh provider verification. No notice deadline or approval was changed.", 409);
        }
        if (RequiresReview(batch, people))
        {
            throw new ReportingException("A captured recipient was a provider system identity. Review recipients and prepare a new notice revision or plan.", 409);
        }
    }
}
