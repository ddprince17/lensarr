using System.Security.Cryptography;
using System.Text;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Provides local permission views and validates explicit, revision-checked administrator choices.</summary>
/// <param name="gate">Shared account-change ownership.</param>
/// <param name="store">Canonical transactional persistence.</param>
/// <param name="queries">Indexed local permission metadata.</param>
/// <param name="clock">The authoritative permission clock.</param>
/// <param name="runtime">Validated freshness configuration.</param>
public sealed class LibraryAccessService(IReportingStore store, ILibraryAccessQueries queries, TimeProvider clock, ReportingRuntime runtime, OperationGate gate)
{
    /// <summary>Reads a bounded permission view without making provider requests.</summary>
    public async Task<PersonLibraryAccessView> ReadAsync(string id, CancellationToken ct)
    {
        var context = await queries.ContextAsync(id, ct).ConfigureAwait(false) ?? throw new ReportingException("Person not found.", 404);
        var person = context.Person;
        var choice = LibraryAccessRules.Choice(person);
        var selected = choice.LegacyAllLibraries ? context.Catalogs.SelectMany(catalog => catalog.Libraries.Select(library => catalog.Id + ":" + library.Id)).ToArray() :
            choice.Mode == LibraryAccessMode.Manual ? choice.LibraryIds : Current(person);
        var editable = selected.Length <= 2000;
        var sources = context.Accounts.Select(account => Source(context, account)).ToArray();
        var permissionSources = sources.Where(source => source.Status != LibraryAccessStatus.NotApplicable).ToArray();
        var status = Current(person).Length > 0 ? LibraryAccessStatus.Verified :
            choice.Mode == LibraryAccessMode.Manual && selected.Length == 0 || permissionSources.Length > 0 && permissionSources.All(source => source.Status == LibraryAccessStatus.Denied)
                ? LibraryAccessStatus.Denied : LibraryAccessStatus.Unknown;
        return new(Revision(person), choice.Mode, status, editable ? selected : [], choice.LegacyAllLibraries,
            editable ? selected.Select(key => Choice(context, key)).ToArray() : [], sources,
            choice.ReviewRequired, editable, selected.Length);
    }

    /// <summary>Searches known local catalog choices with optional person-specific restriction explanations.</summary>
    public async Task<CursorPage<LibraryAccessChoice>> CatalogAsync(string? personId, string? search, string? cursor, int pageSize, CancellationToken ct)
    {
        var page = await queries.CatalogAsync(search ?? "", cursor ?? "", pageSize, ct).ConfigureAwait(false);
        if (personId is null)
        {
            return page;
        }
        var context = await queries.ContextAsync(personId, ct).ConfigureAwait(false) ?? throw new ReportingException("Person not found.", 404);
        return page with { Items = page.Items.Select(item => Choice(context, item.Id)).ToArray() };
    }

    /// <summary>Commits profile preferences and explicit access together under account-change ownership.</summary>
    public async Task SaveAsync(string id, string name, string? email, bool reportEnabled, PersonLibraryAccessInput? input,
        string[]? legacyIds, bool legacyConfirmed, string actor, CancellationToken ct)
    {
        using var lease = await gate.EnterAccountChangeAsync(ct).ConfigureAwait(false);
        var person = await store.ReadAsync<Person>(id, ct).ConfigureAwait(false) ?? throw new ReportingException("Person not found.", 404);
        if (person.IsSystemIdentity || person.MergedIntoId is not null)
        {
            throw new ReportingException("Person not found.", 404);
        }
        if (input is not null)
        {
            if (legacyIds is not null)
            {
                throw new ReportingException("Do not combine typed access choices with legacy permission fields.");
            }
            person = await ApplyAsync(person, input, ct).ConfigureAwait(false);
        }
        person.Name = name.Trim();
        person.Email = string.IsNullOrWhiteSpace(email) ? null : email.Trim();
        person.NameOverridden = true;
        person.EmailOverridden = true;
        person.ReportEnabled = reportEnabled;
        if (legacyIds is not null)
        {
            person.AllowedLibraryIds = legacyIds.Distinct(StringComparer.Ordinal).ToArray();
            person.LibraryAccessConfirmed = legacyConfirmed;
            person.LibraryAccess = null;
        }
        var changes = new List<StoredChange> { ModelJson.Change(person), ModelJson.Change(new AuditEntry
        {
            At = clock.GetUtcNow(), Actor = actor, Action = "person.updated", Detail = person.Name
        }) };
        await ReconcileAsync(changes, ct).ConfigureAwait(false);
        await store.CommitAsync(changes, ct).ConfigureAwait(false);
    }

    /// <summary>Validates a typed access mutation while the caller holds the account-change lease.</summary>
    /// <param name="person">The latest canonical profile.</param>
    /// <param name="input">The explicit current revision and selected known libraries.</param>
    /// <param name="ct">Cancellation before mutation.</param>
    /// <returns>A replacement profile; the caller commits contact preferences and access atomically.</returns>
    public async Task<Person> ApplyAsync(Person person, PersonLibraryAccessInput input, CancellationToken ct)
    {
        if (!Enum.IsDefined(input.Mode) || input.LibraryIds is null || input.LibraryIds.Length > 2000 ||
            input.LibraryIds.Any(string.IsNullOrWhiteSpace) || input.Mode == LibraryAccessMode.Automatic && input.LibraryIds.Length > 0)
        {
            throw new ReportingException("Choose a valid access mode and up to 2000 known libraries.");
        }
        if (!NoticeTokens.Equal(Revision(person), input.Revision ?? ""))
        {
            throw new ReportingException("This person's access changed. Reload and review the current permissions.", 409);
        }
        var context = await queries.ContextAsync(person.Id, ct).ConfigureAwait(false) ?? throw new ReportingException("Person not found.", 404);
        var original = LibraryAccessRules.Choice(person);
        foreach (var id in input.LibraryIds.Distinct(StringComparer.Ordinal))
        {
            var option = Choice(context, id);
            if (!option.Selectable && !original.LibraryIds.Contains(id))
            {
                throw new ReportingException("A selected library is unavailable or restricted. Refresh the library choices.", 409);
            }
        }
        return person with { LibraryAccess = new() { Mode = input.Mode, LibraryIds = input.LibraryIds.Distinct(StringComparer.Ordinal).ToArray() } };
    }

    /// <summary>Appends current derived access to the caller-owned atomic metadata mutation.</summary>
    public Task ReconcileAsync(List<StoredChange> changes, CancellationToken ct) =>
        LibraryAccessReconciliation.AppendAsync(store, changes, clock.GetUtcNow(), TimeSpan.FromHours(runtime.PermissionFreshnessHours), ct);

    internal static string Revision(Person person) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ModelJson.Change(person).Json!)));

    private string[] Current(Person person) => person.LibraryGrants is null ? person.AllowedLibraryIds.Where(id => id != "*").ToArray() :
        person.LibraryGrants.Where(grant => grant.ValidUntil is null || clock.GetUtcNow() < grant.ValidUntil).Select(grant => grant.LibraryId).ToArray();

    private LibraryAccessSource Source(LibraryAccessContext context, ExternalUser account)
    {
        var connection = context.Connections.Single(connection => connection.Id == account.ConnectionId);
        if (connection.Kind is not (ProviderKind.Plex or ProviderKind.Jellyfin))
        {
            return new(connection.Id, connection.Name, connection.Kind, account.Name, LibraryAccessStatus.NotApplicable,
                LibraryAccessReason.NotApplicable, null, null);
        }
        var evidence = context.Evidence.SingleOrDefault(access => access.Id == account.Id);
        var status = evidence?.Status ?? LibraryAccessStatus.Unknown;
        var reason = evidence?.Reason ?? LibraryAccessReason.NotObserved;
        if (!connection.Enabled || evidence is not null && evidence.ServerIdentity != connection.ServerIdentity)
        {
            status = LibraryAccessStatus.Unknown;
            reason = LibraryAccessReason.Unavailable;
        }
        else if (connection.Error is not null)
        {
            status = LibraryAccessStatus.Unknown;
            reason = LibraryAccessReason.Unavailable;
        }
        if (evidence?.VerifiedAt is { } verified && verified.AddHours(runtime.PermissionFreshnessHours) <= clock.GetUtcNow() && status != LibraryAccessStatus.Denied && reason != LibraryAccessReason.ContentRestricted)
        {
            status = LibraryAccessStatus.Unknown;
            reason = LibraryAccessReason.Stale;
        }
        return new(connection.Id, connection.Name, connection.Kind, account.Name, status, reason, evidence?.ObservedAt, evidence?.VerifiedAt)
        {
            Diagnostic = evidence?.Diagnostic,
            SyncSucceeded = connection.Error is null && connection.LastSuccessfulSync is not null,
            SyncFailed = connection.Error is not null,
            LastSuccessfulSync = connection.LastSuccessfulSync
        };
    }

    private LibraryAccessChoice Choice(LibraryAccessContext context, string key)
    {
        var separator = key.IndexOf(':');
        var connectionId = separator > 0 ? key[..separator] : "";
        var connection = context.Connections.SingleOrDefault(connection => connection.Id == connectionId);
        var catalog = context.Catalogs.SingleOrDefault(catalog => catalog.Id == connectionId && catalog.ServerIdentity == connection?.ServerIdentity);
        var library = catalog?.Libraries.SingleOrDefault(library => library.Id == key[(separator + 1)..]);
        if (connection is null || library is null || !connection.Enabled)
        {
            return new(key, connectionId, connection?.Name ?? "Unavailable connection", connection?.Kind ?? ProviderKind.Plex,
                library?.Name ?? "Unavailable saved library", false, LibraryAccessReason.Unavailable);
        }
        var candidate = context.Person with { LibraryAccess = new() { Mode = LibraryAccessMode.Manual, LibraryIds = [key] } };
        candidate = LibraryAccessRules.Reconcile(candidate, context.Accounts, context.Evidence.ToDictionary(access => access.Id),
            context.Connections.ToDictionary(source => source.Id), context.Catalogs, clock.GetUtcNow(), TimeSpan.FromHours(runtime.PermissionFreshnessHours));
        var permitted = candidate.LibraryGrants!.Any(grant => grant.LibraryId == key);
        var reason = context.Evidence.Any(access => access.ConnectionId == connectionId && LibraryAccessRules.KnownReason(access) == LibraryAccessReason.ContentRestricted)
            ? LibraryAccessReason.ContentRestricted : LibraryAccessReason.NoLibraries;
        return new(key, connectionId, connection.Name, connection.Kind, library.Name, permitted, permitted ? null : reason);
    }
}
