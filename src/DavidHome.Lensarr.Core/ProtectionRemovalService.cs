using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Removes one preservation rule without waiting for external import reads.</summary>
/// <param name="store">Atomic canonical persistence and current-rule projections.</param>
/// <param name="gate">Account-state ownership shared with import commits and cleanup execution.</param>
/// <param name="clock">The authoritative audit timestamp.</param>
public sealed class ProtectionRemovalService(IReportingStore store, OperationGate gate, TimeProvider clock)
{
    private readonly IReportingStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly OperationGate _gate = gate ?? throw new ArgumentNullException(nameof(gate));
    private readonly TimeProvider _clock = clock ?? throw new ArgumentNullException(nameof(clock));

    /// <summary>Commits an exact rule deletion and its audit together under current canonical ownership.</summary>
    /// <param name="id">The exact rule identifier; no title or shared-scope expansion is performed.</param>
    /// <param name="actor">The authenticated administrator requesting removal.</param>
    /// <param name="ct">Cancellation while waiting or before the atomic commit.</param>
    /// <returns>A task completing after canonical and derived state are committed.</returns>
    public async Task DeleteAsync(string id, string actor, CancellationToken ct)
    {
        // Imports yield this ownership only for external reads, then reacquire before mutation.
        // Cleanup retains it throughout its decision and physical operation. Never acquire the global gate here.
        using var lease = await _gate.EnterAccountChangeAsync(ct).ConfigureAwait(false);
        await _store.CommitAsync([
            new StoredChange(nameof(Protection), id, null),
            ModelJson.Change(new AuditEntry { At = _clock.GetUtcNow(), Actor = actor, Action = "protection.deleted", Detail = id })
        ], ct).ConfigureAwait(false);
    }
}
