using System.Collections.Concurrent;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Shares synchronization activity across request and background-operation scopes.</summary>
public sealed class SyncStatus
{
    private int activeImports;
    private string? activeConnectionId;
    private int activePhase = -1;
    private readonly ConcurrentDictionary<string, (string ConnectionId, bool Started)> queued = new();

    /// <summary>Whether an import is running in any application scope.</summary>
    public bool Running => Volatile.Read(ref activeImports) > 0;

    /// <summary>Whether at least one explicitly requested import is queued or running.</summary>
    public bool Queued => !queued.IsEmpty;

    /// <summary>The connection currently being imported, or null during catalog reconciliation.</summary>
    public string? ActiveConnectionId => Volatile.Read(ref activeConnectionId);

    /// <summary>The current import phase, including final reconciliation, or null when idle.</summary>
    public SyncPhase? Phase
    {
        get
        {
            var phase = Volatile.Read(ref activePhase);
            return phase < 0 ? null : (SyncPhase)phase;
        }
    }

    /// <summary>Whether a complete-library import request is waiting to start.</summary>
    public bool AllConnectionsQueued => queued.Values.Any(request => !request.Started && request.ConnectionId.Length == 0);

    /// <summary>The individual connections with import requests waiting to start.</summary>
    public string[] QueuedConnectionIds => [.. queued.Values.Where(request => !request.Started && request.ConnectionId.Length > 0)
        .Select(request => request.ConnectionId).Distinct()];

    /// <summary>Tracks a queued import immediately, before the background worker starts it.</summary>
    /// <param name="connectionId">An individual connection identifier, or null for all enabled connections.</param>
    /// <returns>The identifier used to remove this queue notification when work completes.</returns>
    public string RegisterQueued(string? connectionId)
    {
        var id = Guid.NewGuid().ToString("N");
        queued[id] = (connectionId ?? "", false);
        return id;
    }

    /// <summary>Removes a completed or rejected queue notification.</summary>
    /// <param name="id">The identifier returned when the work was queued.</param>
    public void ForgetQueued(string id) => queued.TryRemove(id, out _);

    internal void RequestStarted(string? id)
    {
        if (id is not null && queued.TryGetValue(id, out var request))
        {
            queued.TryUpdate(id, (request.ConnectionId, true), request);
        }
    }

    internal void Started()
    {
        Interlocked.Increment(ref activeImports);
        SetPhase(SyncPhase.Queuing);
    }
    internal void SetPhase(SyncPhase phase) => Volatile.Write(ref activePhase, (int)phase);
    internal void ConnectionStarted(string id) => Volatile.Write(ref activeConnectionId, id);
    internal void ConnectionsCompleted() => Volatile.Write(ref activeConnectionId, null);
    internal void Completed()
    {
        Volatile.Write(ref activeConnectionId, null);
        Volatile.Write(ref activePhase, -1);
        Interlocked.Decrement(ref activeImports);
    }
}
