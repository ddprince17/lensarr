using System.Collections.Concurrent;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Shares synchronization activity across request and background-operation scopes.</summary>
/// <param name="clock">Clock providing monotonic elapsed time and UTC progress timestamps.</param>
public sealed class SyncStatus(TimeProvider? clock = null) : IProgress<ProviderReadProgress>
{
    private readonly TimeProvider clock = clock ?? TimeProvider.System;
    private readonly object progressGate = new();
    private int activeImports;
    private string? activeConnectionId;
    private int activePhase = -1;
    private long batchStarted;
    private long connectionStarted;
    private long phaseStarted;
    private long lastProgress;
    private DateTimeOffset lastProgressAt;
    private long catalogRows;
    private long counterRows;
    private long pages;
    private int? mediaPrepared;
    private int? countersPrepared;
    private int imagesProcessed;
    private int? imagesTotal;
    private int recordsProcessed;
    private int? recordsTotal;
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

    /// <summary>Actual active work; reading this snapshot never advances progress.</summary>
    public SyncProgress? Progress
    {
        get
        {
            lock (progressGate)
            {
                if (!Running || activePhase < 0)
                {
                    return null;
                }
                var now = clock.GetTimestamp();
                return new SyncProgress
                {
                    Phase = (SyncPhase)activePhase,
                    ElapsedMilliseconds = clock.GetElapsedTime(activeConnectionId is null ? batchStarted : connectionStarted, now).TotalMilliseconds,
                    PhaseElapsedMilliseconds = clock.GetElapsedTime(phaseStarted, now).TotalMilliseconds,
                    LastProgressAt = lastProgressAt,
                    LastProgressAgoMilliseconds = clock.GetElapsedTime(lastProgress, now).TotalMilliseconds,
                    CatalogRowsRead = catalogRows,
                    CounterRowsRead = counterRows,
                    PagesRead = pages,
                    MediaPrepared = mediaPrepared,
                    CountersPrepared = countersPrepared,
                    ImagesProcessed = imagesProcessed,
                    ImagesTotal = imagesTotal,
                    RecordsProcessed = recordsProcessed,
                    RecordsTotal = recordsTotal
                };
            }
        }
    }

    /// <inheritdoc />
    public void Report(ProviderReadProgress value)
    {
        lock (progressGate)
        {
            if (!IsCurrent(value.ConnectionId))
            {
                return;
            }
            if (value.Phase is { } phase)
            {
                SetPhaseCore(phase);
            }
            if (value.CatalogRows > 0 || value.CounterRows > 0 || value.Pages > 0)
            {
                catalogRows += Math.Max(0, value.CatalogRows);
                counterRows += Math.Max(0, value.CounterRows);
                pages += Math.Max(0, value.Pages);
                Advanced();
            }
        }
    }

    internal void ReportPrepared(string id, int media, int counters)
    {
        lock (progressGate)
        {
            if (IsCurrent(id) && (mediaPrepared != media || countersPrepared != counters))
            {
                mediaPrepared = media;
                countersPrepared = counters;
                Advanced();
            }
        }
    }

    internal void ReportImages(string id, int processed, int total)
    {
        lock (progressGate)
        {
            if (IsCurrent(id) && Phase == SyncPhase.Artwork && (processed > imagesProcessed || imagesTotal != total))
            {
                imagesProcessed = Math.Max(imagesProcessed, processed);
                imagesTotal = total;
                Advanced();
            }
        }
    }

    internal void ReportStorage(string id, StorageWriteProgress value)
    {
        lock (progressGate)
        {
            if (!IsCurrent(id))
            {
                return;
            }
            SetPhaseCore(value.Stage switch
            {
                StorageWriteStage.Waiting => SyncPhase.WaitingToSave,
                StorageWriteStage.Canonical => SyncPhase.Saving,
                StorageWriteStage.Projection => SyncPhase.UpdatingReports,
                _ => SyncPhase.Committing
            });
            if (value.RecordsProcessed > recordsProcessed || recordsTotal != value.RecordsTotal)
            {
                recordsProcessed = Math.Max(recordsProcessed, value.RecordsProcessed);
                recordsTotal = value.RecordsTotal;
                Advanced();
            }
        }
    }

    private bool IsCurrent(string id) => Running && activeConnectionId == id;

    private void Advanced()
    {
        lastProgress = clock.GetTimestamp();
        lastProgressAt = clock.GetUtcNow();
    }

    private void SetPhaseCore(SyncPhase phase)
    {
        if (activePhase != (int)phase)
        {
            Volatile.Write(ref activePhase, (int)phase);
            phaseStarted = clock.GetTimestamp();
            Advanced();
        }
    }

    private void ResetCounts()
    {
        catalogRows = counterRows = pages = 0;
        mediaPrepared = countersPrepared = null;
        imagesProcessed = recordsProcessed = 0;
        imagesTotal = recordsTotal = null;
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
        lock (progressGate)
        {
            Interlocked.Increment(ref activeImports);
            batchStarted = clock.GetTimestamp();
            ResetCounts();
            SetPhaseCore(SyncPhase.Queuing);
        }
    }
    internal void SetPhase(SyncPhase phase)
    {
        lock (progressGate)
        {
            SetPhaseCore(phase);
        }
    }
    internal void ConnectionStarted(string id)
    {
        lock (progressGate)
        {
            Volatile.Write(ref activeConnectionId, id);
            connectionStarted = clock.GetTimestamp();
            ResetCounts();
            Volatile.Write(ref activePhase, -1);
            SetPhaseCore(SyncPhase.Reading);
        }
    }
    internal void ConnectionsCompleted()
    {
        lock (progressGate)
        {
            Volatile.Write(ref activeConnectionId, null);
            ResetCounts();
            SetPhaseCore(SyncPhase.ReconcilingPeople);
        }
    }
    internal void Completed()
    {
        lock (progressGate)
        {
            Volatile.Write(ref activeConnectionId, null);
            Volatile.Write(ref activePhase, -1);
            Interlocked.Decrement(ref activeImports);
        }
    }
}
