using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Reviews whole-profile identity changes without copying report consent or library permissions.</summary>
/// <param name="store">Transactional profile, account, decision and audit persistence.</param>
/// <param name="gate">Serialization with imports and explicit account adjustments.</param>
/// <param name="runtime">Configured permission freshness.</param>
/// <param name="clock">The authoritative clock for captured identity invalidation.</param>
public sealed class PersonDuplicateService(IReportingStore store, OperationGate gate, TimeProvider? clock = null, ReportingRuntime? runtime = null)
{
    private readonly IReportingStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly OperationGate _gate = gate ?? throw new ArgumentNullException(nameof(gate));

    /// <summary>Combines reviewed profiles while preserving the chosen destination's personal settings.</summary>
    /// <param name="sourceId">The profile to retain as an alias.</param>
    /// <param name="targetId">The profile whose name, email, consent and access settings are kept.</param>
    /// <param name="email">The expected shared email, or null for an explicit general merge.</param>
    /// <param name="actor">The reviewing administrator.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <param name="username">The expected usernames for a name-based suggestion.</param>
    /// <returns>A task completing after the profiles, account links and audit are committed atomically.</returns>
    public async Task MergeAsync(string sourceId, string targetId, string? email, string actor, CancellationToken ct, PersonUsernameMatch? username = null)
    {
        using var lease = await _gate.EnterAsync(ct).ConfigureAwait(false);
        var people = (await _store.ReadAllAsync<Person>(ct).ConfigureAwait(false)).ToDictionary(person => person.Id);
        var source = Required(people, sourceId);
        var target = Required(people, targetId);
        var accounts = await _store.ReadAllAsync<ExternalUser>(ct).ConfigureAwait(false);
        var connections = (await _store.ReadAllAsync<Connection>(ct).ConfigureAwait(false)).ToDictionary(connection => connection.Id);
        var classified = SystemIdentityProfiles.Classify(connections.Values, accounts, people.Values);
        if (classified[source.Id].IsSystemIdentity || classified[target.Id].IsSystemIdentity)
        {
            throw new ReportingException("Provider system identities cannot be reviewed as duplicate people.", 409);
        }
        Validate(source, target, email, username, accounts.Where(account => !SystemIdentityProfiles.IsKnown(account, connections)).ToArray(), people);
        var changes = new List<StoredChange> { ModelJson.Change(source with { MergedIntoId = target.Id }) };
        changes.AddRange(accounts.Where(account => !SystemIdentityProfiles.IsKnown(account, connections) && Identity.PersonId(account.PersonId, people) == source.Id)
            .Select(account => ModelJson.Change(account with { PersonId = target.Id, PersonLinkOverridden = true })));
        changes.Add(ModelJson.Change(Audit(actor, "person.merged", source.Name + " → " + target.Name)));
        var current = accounts.ToDictionary(account => account.Id);
        SystemIdentityProfiles.Normalize(connections, current, people, changes);
        foreach (var account in current.Values.Where(account => !SystemIdentityProfiles.IsKnown(account, connections) &&
            Identity.PersonId(account.PersonId, people) == source.Id).ToArray())
        {
            current[account.Id] = account with { PersonId = target.Id, PersonLinkOverridden = true };
        }
        people[source.Id] = source with { MergedIntoId = target.Id };
        SystemIdentityProfiles.Reclassify(connections, current.Values, people, changes, clock?.GetUtcNow());
        await LibraryAccessReconciliation.AppendAsync(_store, changes, clock?.GetUtcNow() ?? DateTimeOffset.UtcNow,
            TimeSpan.FromHours(runtime?.PermissionFreshnessHours ?? 24), ct).ConfigureAwait(false);
        await _store.CommitAsync(changes, ct).ConfigureAwait(false);
    }

    /// <summary>Dismisses a suggested pair so it remains separate across future imports.</summary>
    /// <param name="sourceId">The first profile under review.</param>
    /// <param name="targetId">The second profile under review.</param>
    /// <param name="email">The email shown in an email-based suggestion.</param>
    /// <param name="actor">The reviewing administrator.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <param name="username">The names shown in a username-based suggestion.</param>
    /// <returns>A task completing after the decision and audit are committed.</returns>
    public async Task KeepSeparateAsync(string sourceId, string targetId, string? email, string actor, CancellationToken ct, PersonUsernameMatch? username = null)
    {
        if (email is null && username is null)
        {
            throw new ReportingException("Provide the email or usernames shown in the suggestion.");
        }
        using var lease = await _gate.EnterAsync(ct).ConfigureAwait(false);
        var people = (await _store.ReadAllAsync<Person>(ct).ConfigureAwait(false)).ToDictionary(person => person.Id);
        var source = Required(people, sourceId);
        var target = Required(people, targetId);
        var accounts = await _store.ReadAllAsync<ExternalUser>(ct).ConfigureAwait(false);
        var connections = (await _store.ReadAllAsync<Connection>(ct).ConfigureAwait(false)).ToDictionary(connection => connection.Id);
        var classified = SystemIdentityProfiles.Classify(connections.Values, accounts, people.Values);
        if (classified[source.Id].IsSystemIdentity || classified[target.Id].IsSystemIdentity)
        {
            throw new ReportingException("Provider system identities cannot be reviewed as duplicate people.", 409);
        }
        Validate(source, target, email, username, accounts.Where(account => !SystemIdentityProfiles.IsKnown(account, connections)).ToArray(), people);
        await _store.CommitAsync([ModelJson.Change(Decision(source.Id, target.Id, PersonEmail.Normalize(email), actor)),
            ModelJson.Change(Audit(actor, "person.kept-separate", source.Name + " / " + target.Name))], ct).ConfigureAwait(false);
    }

    internal static PersonDuplicateDecision Decision(string first, string second, string? email, string actor)
    {
        var ids = new[] { first, second }.Order(StringComparer.Ordinal).ToArray();
        return new PersonDuplicateDecision
        {
            Id = Identity.For("person-distinct", ids[0], ids[1]),
            FirstPersonId = ids[0],
            SecondPersonId = ids[1],
            Email = email,
            Actor = actor
        };
    }

    private static Person Required(Dictionary<string, Person> people, string id) => people.GetValueOrDefault(id) ??
        throw new ReportingException("Person not found.", 404);

    private static void Validate(Person source, Person target, string? expectedEmail, PersonUsernameMatch? username, ExternalUser[] accounts, Dictionary<string, Person> people)
    {
        if (source.Id == target.Id || source.MergedIntoId is not null || target.MergedIntoId is not null)
        {
            throw new ReportingException("These profiles changed. Refresh the matches and review them again.", 409);
        }
        if (expectedEmail is not null && username is not null)
        {
            throw new ReportingException("Review one matching email or username pair at a time.");
        }
        if (username is not null)
        {
            bool HasName(Person person, string name)
            {
                var linked = accounts.Where(account => Identity.PersonId(account.PersonId, people) == person.Id).ToArray();
                return person.Name == name && !linked.Any(account => ImportedPerson.IsPlaceholderName(name, account.ExternalId)) ||
                    linked.Any(account => account.IdentityResolved && account.Name == name && !ImportedPerson.IsPlaceholderName(name, account.ExternalId));
            }
            if (!PersonUsername.Matches(PersonUsername.Normalize(username.First), PersonUsername.Normalize(username.Second)) ||
                !(HasName(source, username.First) && HasName(target, username.Second) || HasName(source, username.Second) && HasName(target, username.First)))
            {
                throw new ReportingException("The matching usernames changed. Refresh the matches and review them again.", 409);
            }
            return;
        }
        if (expectedEmail is null)
        {
            return;
        }
        var email = PersonEmail.Normalize(expectedEmail);
        bool Matches(Person person) => email is not null && (PersonEmail.Normalize(person.Email) == email ||
            accounts.Any(account => Identity.PersonId(account.PersonId, people) == person.Id && PersonEmail.Normalize(account.Email) == email));
        if (!Matches(source) || !Matches(target))
        {
            throw new ReportingException("The shared email changed. Refresh the matches and review them again.", 409);
        }
    }

    private static AuditEntry Audit(string actor, string action, string detail) =>
        new() { At = DateTimeOffset.UtcNow, Actor = actor, Action = action, Detail = detail };
}
