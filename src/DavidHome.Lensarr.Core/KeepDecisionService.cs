using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Coordinates versioned keep decisions with account preparation and exact plan execution claims.</summary>
/// <param name="store">Canonical request lookup.</param>
/// <param name="requests">Atomic request/protection/audit persistence.</param>
/// <param name="gate">The account-change lease; never reenters the global gate.</param>
/// <param name="coordinator">Per-plan cancellation and execution coordination.</param>
public sealed class KeepDecisionService(IReportingStore store, IKeepRequestStore requests, OperationGate gate, CleanupCoordinator coordinator)
{
    /// <summary>Applies a versioned answer without touching mail, capabilities, deadlines or execution authorization.</summary>
    /// <param name="id">The existing request key.</param>
    /// <param name="command">Expected versions and server-derived audit identity.</param>
    /// <param name="ct">Caller cancellation.</param>
    /// <returns>The committed current row.</returns>
    public async Task<KeepRequestRow> DecideAsync(string id, KeepDecisionCommand command, CancellationToken ct)
    {
        if (command.Decision is not ("accepted" or "declined") || command.ExpectedVersion < 0 || command.ExpectedPlanRevision < 0)
        {
            throw new ReportingException("Choose an answer with the current request and plan versions.");
        }
        command = command with { Reason = KeepReasons.Normalize(command.Reason, false) };
        using var lease = await gate.EnterAccountChangeAsync(ct).ConfigureAwait(false);
        var keep = await store.ReadAsync<KeepRequest>(id, ct).ConfigureAwait(false) ?? throw new ReportingException("Keep request not found.", 404);
        using var claim = await coordinator.EnterAsync(keep.BatchId, ct).ConfigureAwait(false);
        return await requests.DecideAsync(id, keep.BatchId, command, ct).ConfigureAwait(false);
    }

    /// <summary>Coordinates one atomic pending selection with the same account-then-plan ordering as individual answers.</summary>
    /// <param name="items">Explicit displayed rows and expectations.</param>
    /// <param name="decision">The shared accepted or declined answer.</param>
    /// <param name="actor">The authenticated administrator identity.</param>
    /// <param name="ct">Caller cancellation.</param>
    /// <returns>The committed selected rows without any workspace reload.</returns>
    public async Task<KeepBulkDecisionResult> DecideBulkAsync(KeepDecisionSelection[] items, string decision, string actor, CancellationToken ct)
    {
        var selected = KeepBulkDecisionRules.Normalize(decision, items);
        using var lease = await gate.EnterAccountChangeAsync(ct).ConfigureAwait(false);
        var current = await store.ReadManyAsync<KeepRequest>(selected.Select(item => item.Id).ToArray(), ct).ConfigureAwait(false);
        if (current.Length != selected.Length)
        {
            throw KeepBulkDecisionRules.Conflict("selectionUnavailable", selected.Select(item => item.Id),
                "The selected requests are unavailable. Refresh the selected rows and review them before deciding.");
        }
        var resolved = current.ToDictionary(item => item.Id, item => item.BatchId, StringComparer.Ordinal);
        var claims = new List<IDisposable>();
        try
        {
            foreach (var plan in resolved.Values.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
            {
                claims.Add(await coordinator.EnterAsync(plan, ct).ConfigureAwait(false));
            }
            return await requests.DecideBulkAsync(selected, resolved, decision, actor, ct).ConfigureAwait(false);
        }
        finally
        {
            for (var index = claims.Count - 1; index >= 0; index--)
            {
                claims[index].Dispose();
            }
        }
    }

}
