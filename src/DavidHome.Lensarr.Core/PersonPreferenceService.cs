using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Applies bounded, reviewed person preferences under account-state ownership.</summary>
/// <param name="store">Transactional document persistence.</param>
/// <param name="clock">The authoritative clock for permission availability.</param>
/// <param name="runtime">Validated automatic permission freshness.</param>
/// <param name="gate">Shared account-state and cleanup ownership.</param>
public sealed class PersonPreferenceService(IReportingStore store, OperationGate gate, TimeProvider? clock = null, ReportingRuntime? runtime = null)
{
    private readonly IReportingStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly OperationGate _gate = gate ?? throw new ArgumentNullException(nameof(gate));

    /// <summary>Validates every selected canonical person before committing preferences and audit together.</summary>
    /// <param name="accessAction">An explicit synced or empty-manual access action.</param>
    /// <param name="ids">Explicit selected identifiers, bounded to 200 entries.</param>
    /// <param name="libraryAccessConfirmed">Confirmation choice, or null to retain each value.</param>
    /// <param name="reportEnabled">Notice choice, or null to retain each value.</param>
    /// <param name="actor">Administrator performing the review.</param>
    /// <param name="ct">Cancellation while waiting or before the atomic commit.</param>
    /// <returns>Counts of changed and unchanged distinct people.</returns>
    public async Task<(int Changed, int Unchanged)> UpdateAsync(string[] ids, bool? libraryAccessConfirmed, bool? reportEnabled, string actor, CancellationToken ct, LibraryAccessAction? accessAction = null)
    {
        if (ids is null || ids.Length is 0 or > 200 ||
            ids.Any(string.IsNullOrWhiteSpace) ||
            (libraryAccessConfirmed is null && reportEnabled is null && accessAction is null) ||
            accessAction is not null && (!Enum.IsDefined(accessAction.Value) || libraryAccessConfirmed is not null))
        {
            throw new ReportingException("Select up to 200 people and at least one setting.");
        }

        var selectedIds = ids.Distinct(StringComparer.Ordinal).ToArray();
        using var lease = await _gate.EnterAccountChangeAsync(ct).ConfigureAwait(false);
        var people = new List<Person>();
        foreach (var id in selectedIds)
        {
            var person = await _store.ReadAsync<Person>(id, ct).ConfigureAwait(false);
            if (person is null || person.MergedIntoId is not null || person.IsSystemIdentity)
            {
                throw new ReportingException("A selected person no longer exists or has been merged. Refresh and select again.", 409);
            }
            people.Add(person);
        }

        var changed = people.Where(person =>
            (libraryAccessConfirmed.HasValue && person.LibraryAccessConfirmed != libraryAccessConfirmed.Value) ||
            (reportEnabled.HasValue && person.ReportEnabled != reportEnabled.Value) ||
            (accessAction == LibraryAccessAction.UseSyncedAccess && (person.LibraryAccess?.Mode != LibraryAccessMode.Automatic)) ||
            (accessAction == LibraryAccessAction.NoLibraries && (person.LibraryAccess?.Mode != LibraryAccessMode.Manual ||
                person.LibraryAccess.LibraryIds.Length > 0 || person.LibraryAccess.LegacyAllLibraries))).ToArray();
        foreach (var person in changed)
        {
            person.LibraryAccessConfirmed = libraryAccessConfirmed ?? person.LibraryAccessConfirmed;
            person.ReportEnabled = reportEnabled ?? person.ReportEnabled;
            if (accessAction is not null)
            {
                person.LibraryAccess = new PersonLibraryAccess
                {
                    Mode = accessAction == LibraryAccessAction.UseSyncedAccess ? LibraryAccessMode.Automatic : LibraryAccessMode.Manual
                };
            }
            else if (libraryAccessConfirmed is not null)
            {
                person.LibraryAccess = null;
            }
        }
        if (changed.Length > 0)
        {
            var changes = changed.Select(ModelJson.Change).ToList();
            changes.Add(ModelJson.Change(new AuditEntry
            {
                At = DateTimeOffset.UtcNow,
                Actor = actor,
                Action = "people.bulk_updated",
                Detail = $"Changed {changed.Length} people; unchanged {people.Count - changed.Length}; library confirmation {libraryAccessConfirmed?.ToString() ?? "unchanged"}; notice inclusion {reportEnabled?.ToString() ?? "unchanged"}; access action {accessAction?.ToString() ?? "unchanged"}."
            }));
            await LibraryAccessReconciliation.AppendAsync(_store, changes, clock?.GetUtcNow() ?? DateTimeOffset.UtcNow,
                TimeSpan.FromHours(runtime?.PermissionFreshnessHours ?? 24), ct).ConfigureAwait(false);
            await _store.CommitAsync(changes, ct).ConfigureAwait(false);
        }
        return (changed.Length, people.Count - changed.Length);
    }
}
