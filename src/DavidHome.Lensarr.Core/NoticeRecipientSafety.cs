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
        bool Invalid(Person person) => person.IsSystemIdentity ||
            person.SystemIdentityInvalidatedAt is { } invalidated &&
            (batch.NoticesStartedAt is null || invalidated >= batch.NoticesStartedAt);
        if (people.TryGetValue(id, out var original) && Invalid(original))
        {
            return true;
        }
        return people.TryGetValue(Identity.PersonId(id, people), out var canonical) && Invalid(canonical);
    }

    internal static async Task EnsureAsync(IReportingStore store, CleanupBatch batch, CancellationToken ct)
    {
        if (batch.NoticeRecipientIds.Length == 0)
        {
            return;
        }
        if (RequiresReview(batch, await PeopleAsync(store, ct).ConfigureAwait(false)))
        {
            throw new ReportingException("A captured recipient was a provider system identity. Review recipients and prepare a new notice revision or plan.", 409);
        }
    }
}
