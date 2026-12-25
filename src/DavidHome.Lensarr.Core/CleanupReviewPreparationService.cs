using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Prepares immutable review generations without executing provider mutations or extending notice waits.</summary>
/// <param name="reviews">Durable preparation claims and coherent evidence.</param>
/// <param name="sync">Read-only server identity checks for the selected connections.</param>
/// <param name="cleanup">Existing exact operation planning and selective manager verification.</param>
/// <param name="clock">The authoritative deadline and freshness clock.</param>
public sealed class CleanupReviewPreparationService(ICleanupReviewStore reviews, SyncService sync, CleanupService cleanup, TimeProvider clock)
{
    /// <summary>Processes one still-owned generation; only actual Ready work refreshes external provider evidence.</summary>
    /// <param name="job">The exact durable worker claim.</param>
    /// <param name="ct">Host or lease cancellation.</param>
    /// <returns>Whether a complete immutable snapshot was published.</returns>
    public async Task<bool> ProcessAsync(CleanupReviewJob job, CancellationToken ct)
    {
        var current = job.ForReady && job.Deadline <= clock.GetUtcNow();
        if (!await reviews.PhaseAsync(job, "checkingScope", clock.GetUtcNow(), ct).ConfigureAwait(false))
        {
            return false;
        }
        var evidence = await reviews.CaptureAsync(job, clock.GetUtcNow(), ct).ConfigureAwait(false);
        if (evidence is null)
        {
            return false;
        }
        var snapshot = new LibrarySnapshot(evidence.Connections, [], [], [], [], [], [], [], [], []);
        var candidates = evidence.Candidates.ToDictionary(candidate => candidate.Metrics.Item.Key, StringComparer.Ordinal);
        var issues = new Dictionary<string, string>(StringComparer.Ordinal);
        if (current)
        {
            if (!await reviews.PhaseAsync(job, "refreshingSources", clock.GetUtcNow(), ct).ConfigureAwait(false))
            {
                return false;
            }
            // Probe once per participating server. Publication still compares the captured safety
            // generation, so concurrent changes cannot silently replace the reviewed evidence.
            var selected = evidence.Candidates.Where(candidate => candidate.Eligible)
                .SelectMany(candidate => candidate.Metrics.Item.Sources).Select(source => source.ConnectionId).ToHashSet();
            foreach (var connection in evidence.Connections.Where(connection => selected.Contains(connection.Id)))
            {
                ct.ThrowIfCancellationRequested();
                var issue = await sync.CleanupReviewIssueAsync(connection, job.BatchId, ct).ConfigureAwait(false);
                if (issue is not null)
                {
                    issues.Add(connection.Id, issue);
                }
            }
        }
        var items = new List<CleanupReviewItem>();
        if (!await reviews.PhaseAsync(job, "checkingOperations", clock.GetUtcNow(), ct).ConfigureAwait(false))
        {
            return false;
        }
        foreach (var target in evidence.Batch.Targets)
        {
            ct.ThrowIfCancellationRequested();
            candidates.TryGetValue(target.ItemKey, out var candidate);
            var reasons = candidate?.Reasons.ToList() ?? ["Title is no longer available."];
            if (candidate is not null)
            {
                reasons.AddRange(candidate.Metrics.Item.Sources.Select(source => source.ConnectionId)
                    .Distinct().Where(issues.ContainsKey).Select(id => issues[id]));
            }
            var actions = candidate is null ? [] : current && reasons.Count == 0
                ? await cleanup.ActionsAsync(candidate.Metrics.Item, snapshot, reasons, ct).ConfigureAwait(false)
                : CleanupActions.Build(candidate.Metrics.Item, snapshot, reasons);
            items.Add(new()
            {
                ItemKey = target.ItemKey,
                Title = target.Title,
                Kind = candidate?.Metrics.Item.Kind ?? MediaKind.Movie,
                ScopeKind = target.ScopeKind,
                EpisodeLabels = target.EpisodeLabels,
                FileCount = candidate?.Metrics.Item.AssetKeys.Length ?? 0,
                EstimatedBytes = candidate?.Metrics.Item.EstimatedBytes,
                Fingerprint = candidate?.Metrics.Item.Fingerprint,
                Eligible = candidate is not null && candidate.Eligible && reasons.Count == 0,
                Reasons = [.. reasons.Distinct()],
                Actions = actions
            });
        }
        var review = new CleanupExecutionReview
        {
            BatchId = job.BatchId,
            BatchRevision = job.Revision,
            CreatedAt = evidence.CheckedAt,
            ExpiresAt = evidence.ValidUntil,
            Items = [.. items],
            Stamp = CleanupActions.ReviewStamp(items)
        };
        if (!await reviews.PhaseAsync(job, "saving", clock.GetUtcNow(), ct).ConfigureAwait(false))
        {
            return false;
        }
        return await reviews.CompleteAsync(job, evidence, review, clock.GetUtcNow(), ct).ConfigureAwait(false);
    }
}
