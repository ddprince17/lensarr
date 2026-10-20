using System.Collections.Concurrent;

namespace DavidHome.MediaLibrary.Reporting.Core;

/// <summary>Shares synchronization activity across request and background-operation scopes.</summary>
public sealed class SyncStatus
{
    private int activeImports;
    private string? activeConnectionId;
    private readonly ConcurrentDictionary<string, string> queued = new();

    /// <summary>Whether an import is running in any application scope.</summary>
    public bool Running => Volatile.Read(ref activeImports) > 0;

    /// <summary>Whether at least one explicitly requested import is queued or running.</summary>
    public bool Queued => !queued.IsEmpty;

    /// <summary>The connection currently being imported, or null during catalog reconciliation.</summary>
    public string? ActiveConnectionId => Volatile.Read(ref activeConnectionId);

    /// <summary>Whether a complete-library import is queued.</summary>
    public bool AllConnectionsQueued => queued.Values.Contains("");

    /// <summary>The individual connections with queued import requests.</summary>
    public string[] QueuedConnectionIds => queued.Values.Where(id => id.Length > 0).Distinct().ToArray();

    /// <summary>Tracks a queued import immediately, before the background worker starts it.</summary>
    /// <param name="connectionId">An individual connection identifier, or null for all enabled connections.</param>
    /// <returns>The identifier used to remove this queue notification when work completes.</returns>
    public string RegisterQueued(string? connectionId)
    {
        var id = Guid.NewGuid().ToString("N");
        queued[id] = connectionId ?? "";
        return id;
    }

    /// <summary>Removes a completed or rejected queue notification.</summary>
    /// <param name="id">The identifier returned when the work was queued.</param>
    public void ForgetQueued(string id) => queued.TryRemove(id, out _);

    internal void Started() => Interlocked.Increment(ref activeImports);
    internal void ConnectionStarted(string id) => Volatile.Write(ref activeConnectionId, id);
    internal void Completed()
    {
        Volatile.Write(ref activeConnectionId, null);
        Interlocked.Decrement(ref activeImports);
    }
}
