using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Reviews provider-account links without deleting activity or copying report entitlements.</summary>
/// <param name="store">Transactional persistence for accounts, canonical people and audit events.</param>
/// <param name="gate">Shared serialization with imports, person changes and cleanup decisions.</param>
/// <param name="runtime">Configured permission freshness.</param>
/// <param name="clock">The authoritative clock for captured identity invalidation.</param>
public sealed class PersonAccountService(IReportingStore store, OperationGate gate, TimeProvider? clock = null, ReportingRuntime? runtime = null)
{
    private readonly IReportingStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly OperationGate _gate = gate ?? throw new ArgumentNullException(nameof(gate));

    /// <summary>Moves one provider account to a reviewed, unmerged person and records the change atomically.</summary>
    /// <param name="accountId">The stable imported account document identifier.</param>
    /// <param name="personId">The destination canonical person identifier.</param>
    /// <param name="previousPersonId">The expected current canonical person, when the caller supplies a concurrency check.</param>
    /// <param name="actor">The authenticated administrator making the adjustment.</param>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>A task completing after the account and audit event are committed.</returns>
    public async Task LinkAsync(string accountId, string personId, string? previousPersonId, string actor, CancellationToken ct)
    {
        using var lease = await _gate.EnterAccountChangeAsync(ct).ConfigureAwait(false);
        var user = await _store.ReadAsync<ExternalUser>(accountId, ct).ConfigureAwait(false) ?? throw new ReportingException("External account not found.", 404);
        var provider = await _store.ReadAsync<Connection>(user.ConnectionId, ct).ConfigureAwait(false);
        if (provider is not null && ProviderSystemIdentity.IsKnown(provider.Kind, user.ExternalId))
        {
            throw new ReportingException("This provider account represents unidentified activity and cannot be linked or unlinked as a person.", 409);
        }
        var people = (await _store.ReadAllAsync<Person>(ct).ConfigureAwait(false)).ToDictionary(person => person.Id);
        var person = people.GetValueOrDefault(personId) ?? throw new ReportingException("Person not found.", 404);
        if (person.MergedIntoId is not null)
        {
            throw new ReportingException("Select the destination person, not a merged alias.");
        }
        if (previousPersonId is not null && Identity.PersonId(user.PersonId, people) != previousPersonId)
        {
            throw new ReportingException("This account's link changed. Refresh the account list and select it again.", 409);
        }
        if (Identity.PersonId(user.PersonId, people) == person.Id)
        {
            return;
        }
        var sourceId = Identity.PersonId(user.PersonId, people);
        var accounts = await _store.ReadAllAsync<ExternalUser>(ct).ConfigureAwait(false);
        var providers = (await _store.ReadAllAsync<Connection>(ct).ConfigureAwait(false)).ToDictionary(connection => connection.Id);
        var changes = new List<StoredChange>
        {
            ModelJson.Change(user with { PersonId = person.Id, PersonLinkOverridden = true }),
            ModelJson.Change(Audit(actor, "account.linked", user.Name + " → " + person.Name))
        };
        if (people.TryGetValue(sourceId, out var source) &&
            !accounts.Any(account => account.Id != user.Id && !SystemIdentityProfiles.IsKnown(account, providers) && Identity.PersonId(account.PersonId, people) == sourceId))
        {
            var merged = source with { MergedIntoId = person.Id };
            people[sourceId] = merged;
            changes.Add(ModelJson.Change(merged));
        }
        var current = accounts.ToDictionary(account => account.Id);
        SystemIdentityProfiles.Normalize(providers, current, people, changes);
        current[user.Id] = user with { PersonId = person.Id, PersonLinkOverridden = true };
        SystemIdentityProfiles.Reclassify(providers, current.Values, people, changes, clock?.GetUtcNow());
        await LibraryAccessReconciliation.AppendAsync(_store, changes, clock?.GetUtcNow() ?? DateTimeOffset.UtcNow,
            TimeSpan.FromHours(runtime?.PermissionFreshnessHours ?? 24), ct).ConfigureAwait(false);
        await _store.CommitAsync(changes, ct).ConfigureAwait(false);
    }

    /// <summary>Detaches an account into a separate profile while retaining at least one linked account on the current profile.</summary>
    /// <param name="accountId">The stable imported account document identifier.</param>
    /// <param name="personId">The expected current canonical person, preventing stale unlink actions.</param>
    /// <param name="actor">The authenticated administrator making the adjustment.</param>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>The new independent profile, with no copied library access, notice consent or local-login link.</returns>
    public async Task<Person> UnlinkAsync(string accountId, string personId, string actor, CancellationToken ct)
    {
        using var operation = ReportingActivity.Source.StartActivity("account.unlink");
        using var wait = ReportingActivity.Source.StartActivity("account.unlink.gate-wait");
        using var lease = await _gate.EnterAccountChangeAsync(ct).ConfigureAwait(false);
        wait?.Stop();
        using var preparation = ReportingActivity.Source.StartActivity("account.unlink.prepare");
        var user = await _store.ReadAsync<ExternalUser>(accountId, ct).ConfigureAwait(false) ?? throw new ReportingException("External account not found.", 404);
        var provider = await _store.ReadAsync<Connection>(user.ConnectionId, ct).ConfigureAwait(false);
        if (provider is not null && ProviderSystemIdentity.IsKnown(provider.Kind, user.ExternalId))
        {
            throw new ReportingException("This provider account represents unidentified activity and cannot be linked or unlinked as a person.", 409);
        }
        var people = (await _store.ReadAllAsync<Person>(ct).ConfigureAwait(false)).ToDictionary(person => person.Id);
        if (!people.ContainsKey(personId))
        {
            throw new ReportingException("Person not found.", 404);
        }
        if (Identity.PersonId(user.PersonId, people) != personId)
        {
            throw new ReportingException("This account's link changed. Refresh the linked accounts before unlinking it.", 409);
        }
        var accounts = await _store.ReadAllAsync<ExternalUser>(ct).ConfigureAwait(false);
        var providers = (await _store.ReadAllAsync<Connection>(ct).ConfigureAwait(false)).ToDictionary(connection => connection.Id);
        if (!accounts.Any(account => account.Id != user.Id && !SystemIdentityProfiles.IsKnown(account, providers) && Identity.PersonId(account.PersonId, people) == personId))
        {
            throw new ReportingException("A profile must keep at least one linked account. Link another account before unlinking this one.", 409);
        }
        var separate = new Person { LibraryAccess = new(), Name = string.IsNullOrWhiteSpace(user.Name) ? "Account " + user.ExternalId : user.Name, Email = user.Email };
        var changes = new List<StoredChange>
        {
            ModelJson.Change(separate), ModelJson.Change(user with { PersonId = separate.Id, PersonLinkOverridden = true }),
            ModelJson.Change(Audit(actor, "account.unlinked", user.Name + " detached from " + people[personId].Name))
        };
        var email = PersonEmail.Normalize(user.Email);
        var sharedEmail = email is not null && (PersonEmail.Normalize(people[personId].Email) == email ||
            accounts.Any(account => account.Id != user.Id && Identity.PersonId(account.PersonId, people) == personId && PersonEmail.Normalize(account.Email) == email));
        changes.Add(ModelJson.Change(PersonDuplicateService.Decision(personId, separate.Id, sharedEmail ? email : null, actor)));
        var current = accounts.ToDictionary(account => account.Id);
        SystemIdentityProfiles.Normalize(providers, current, people, changes);
        current[user.Id] = user with { PersonId = separate.Id, PersonLinkOverridden = true };
        people[separate.Id] = separate;
        SystemIdentityProfiles.Reclassify(providers, current.Values, people, changes, clock?.GetUtcNow());
        preparation?.Stop();
        await LibraryAccessReconciliation.AppendAsync(_store, changes, clock?.GetUtcNow() ?? DateTimeOffset.UtcNow,
            TimeSpan.FromHours(runtime?.PermissionFreshnessHours ?? 24), ct).ConfigureAwait(false);
        await _store.CommitAsync(changes, ct).ConfigureAwait(false);
        return separate;
    }

    private static AuditEntry Audit(string actor, string action, string detail) =>
        new()
        {
            At = DateTimeOffset.UtcNow,
            Actor = actor,
            Action = action,
            Detail = detail
        };
}
