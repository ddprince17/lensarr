using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Models;
using Microsoft.Extensions.Logging;

namespace DavidHome.MediaLibrary.Reporting.Core;

/// <summary>Implements preview, approval, notices, fresh checks and recoverable deletion outcomes.</summary>
/// <param name="store">Transactional application document persistence.</param>
/// <param name="catalog">Logical catalog reconciliation and snapshot access.</param>
/// <param name="analytics">Deduplicated catalog and canonical-person statistics.</param>
/// <param name="sync">Complete provider synchronization and live session sampling.</param>
/// <param name="gate">The shared gate that serializes operations affecting cleanup decisions.</param>
/// <param name="runtime">Immutable flags identifying an isolated demo or production runtime.</param>
/// <param name="logger">Reports handled operation failures with their original diagnostic evidence.</param>
/// <param name="diagnostics">Removes saved credentials before logging.</param>
public sealed class CleanupService(IReportingStore store, CatalogService catalog, AnalyticsService analytics,
    SyncService sync, OperationGate gate, ReportingRuntime runtime, ILogger<CleanupService> logger, IExceptionDiagnostics diagnostics)
{
    private readonly ILogger<CleanupService> _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    private readonly IExceptionDiagnostics _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
    private readonly IReportingStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly CatalogService _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
    private readonly AnalyticsService _analytics = analytics ?? throw new ArgumentNullException(nameof(analytics));
    private readonly SyncService _sync = sync ?? throw new ArgumentNullException(nameof(sync));
    private readonly OperationGate _gate = gate ?? throw new ArgumentNullException(nameof(gate));
    private readonly ReportingRuntime _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
    /// <summary>Rejects invalid or unsupported cleanup criteria before evaluating or saving a plan.</summary>
    /// <param name="policy">The administrator cleanup criteria, independent of safety checks.</param>
    public static void Validate(CleanupPolicy policy)
    {
        if (policy.InactiveDays is < 1 or > 36500 || policy.MinimumAgeDays is < 1 or > 36500 ||
            policy.NeverPlayedAgeDays is < 1 or > 36500 || policy.MaximumPlays < 0 || policy.MinimumSizeBytes < 0 ||
            policy.Kinds.Length == 0 || policy.Kinds.Any(x => x == MediaKind.Episode))
        {
            throw new ReportingException("Use positive age limits and movie/series cleanup. Counts and sizes cannot be negative.");
        }
    }

    /// <summary>Evaluates criteria and independent safeguards without saving a draft or deleting media.</summary>
    /// <param name="policy">The administrator cleanup criteria, independent of safety checks.</param>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>Current eligible and blocked titles with the reasons for each decision.</returns>
    public async Task<CleanupCandidate[]> PreviewAsync(CleanupPolicy policy, CancellationToken ct = default)
    {
        Validate(policy);
        var snapshot = await _catalog.ReadAsync(ct).ConfigureAwait(false);
        var settings = await _store.ReadAsync<AppSettings>("settings", ct).ConfigureAwait(false) ?? new();
        return Evaluate(snapshot, settings, policy, await _store.ReadAllAsync<KeepRequest>(ct).ConfigureAwait(false), DateTimeOffset.UtcNow, await UncertainKeysAsync(ct).ConfigureAwait(false));
    }

    /// <summary>Summarizes the default policy using an already-read dashboard snapshot without downloading every candidate.</summary>
    /// <param name="snapshot">The current complete reporting snapshot.</param>
    /// <param name="settings">The cleanup and playback settings for this request.</param>
    /// <param name="now">The current evaluation instant.</param>
    /// <param name="ct">Cancellation requested by the client or host shutdown.</param>
    /// <returns>Eligible title count and known size, retaining pending-request and uncertain-outcome checks.</returns>
    public async Task<CleanupSummary> SummarizeAsync(LibrarySnapshot snapshot, AppSettings settings, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(settings);
        var candidates = Evaluate(snapshot, settings, new(), await _store.ReadAllAsync<KeepRequest>(ct).ConfigureAwait(false),
            now, await UncertainKeysAsync(ct).ConfigureAwait(false));
        var eligible = candidates.Where(candidate => candidate.Eligible).ToArray();
        return new CleanupSummary
        {
            EligibleTitles = eligible.Length,
            EstimatedBytes = eligible.Sum(candidate => candidate.Metrics.Item.EstimatedBytes ?? 0)
        };
    }

    /// <summary>Evaluates history health, age, playback, exceptions, asset verification and pending requests.</summary>
    /// <param name="snapshot">The coherent imported catalog and evidence snapshot.</param>
    /// <param name="settings">Editable application analytics or provider configuration.</param>
    /// <param name="policy">The administrator cleanup criteria, independent of safety checks.</param>
    /// <param name="keepRequests">Recipient requests whose pending state prevents deletion.</param>
    /// <param name="now">The current evaluation or observation timestamp.</param>
    /// <param name="uncertainKeys">Title identifiers with unresolved prior irreversible outcomes.</param>
    /// <returns>Each title&apos;s eligibility and all applicable blocking or selection reasons.</returns>
    public CleanupCandidate[] Evaluate(LibrarySnapshot snapshot, AppSettings settings, CleanupPolicy policy,
        IEnumerable<KeepRequest> keepRequests, DateTimeOffset now, HashSet<string>? uncertainKeys = null)
    {
        var connections = snapshot.Connections.ToDictionary(x => x.Id);
        var history = new CleanupHistoryEvaluator(snapshot.Connections, settings, now);
        var pending = keepRequests.Where(x => x.Status == "pending").Select(x => x.ItemKey).ToHashSet();
        var duplicatedAssets = snapshot.Titles.SelectMany(x => x.AssetKeys.Select(a => (a, x.Key)))
            .GroupBy(x => x.a).Where(x => x.Select(y => y.Key).Distinct().Count() > 1).Select(x => x.Key).ToHashSet();
        return
        [
            .. _analytics.Titles(snapshot, settings, now).Where(x => policy.Kinds.Contains(x.Item.Kind))
                .Where(x => policy.LibraryIds.Length == 0 || x.Item.LibraryIds.Intersect(policy.LibraryIds).Any())
                .Select(metric =>
                {
                    return Assess(metric, snapshot.Connections, snapshot.Protections, settings, policy, keepRequests, now,
                        duplicatedAssets, uncertainKeys);
                }).OrderBy(x => x.Metrics.LastPlayedAt).ThenByDescending(x => x.Metrics.Item.EstimatedBytes)
        ];
    }


    /// <summary>Assesses one precomputed title using the same policy and independent safety checks as deletion.</summary>
    public static CleanupCandidate Assess(TitleMetrics metric, Connection[] sourceConnections, Protection[] protections,
        AppSettings settings, CleanupPolicy policy, IEnumerable<KeepRequest> keepRequests, DateTimeOffset now,
        HashSet<string> duplicatedAssets, HashSet<string>? uncertainKeys = null, bool partialOverlap = false)
    {
        var connections = sourceConnections.ToDictionary(connection => connection.Id);
        var pending = keepRequests.Where(request => request.Status == "pending").Select(request => request.ItemKey).ToHashSet();
        var history = new CleanupHistoryEvaluator(sourceConnections, settings, now);
        var item = metric.Item;
        var reasons = new List<string>();
        metric.ProtectionReasons = ProtectionService.Reasons(item, protections, now);
        reasons.AddRange(metric.ProtectionReasons.Select(x => "Protected: " + x));
        if (uncertainKeys?.Contains(item.Key) == true || item.Aliases.Any(x => uncertainKeys?.Contains(x) == true))
        {
            reasons.Add("A prior deletion outcome is uncertain; verify and resolve it before planning this title again");
        }
        if (pending.Contains(item.Key) || item.Aliases.Any(pending.Contains))
        {
            reasons.Add("Pending keep request");
        }
        var needed = now.AddDays(-policy.InactiveDays);
        var historyWindow = metric.LastPlayedAt.HasValue ? needed : now.AddDays(-Math.Max(policy.InactiveDays, policy.NeverPlayedAgeDays));
        var historyAssessment = history.Evaluate(item, historyWindow);
        reasons.AddRange(historyAssessment.Reasons);
        if (!item.SharedAssetsVerified)
        {
            reasons.Add("File identity is unverified or inconsistent; configure storage mappings");
        }
        if (item.AssetKeys.Any(duplicatedAssets.Contains))
        {
            reasons.Add("Files are also referenced by another title");
        }
        if (item.Sources.Any(x => !connections[x.ConnectionId].DeletionEnabled))
        {
            reasons.Add("Deletion is disabled on a source media server");
        }
        var assetSets = SourceAssetSets(item, connections);
        if (partialOverlap || assetSets.Values.Any(a => assetSets.Values.Any(b => a.Overlaps(b) && !a.SetEquals(b))))
        {
            reasons.Add("Media-server editions partially overlap; resolve the file mapping before deleting whole items");
        }
        if (item.LatestAddedAt > now.AddDays(-policy.MinimumAgeDays))
        {
            reasons.Add("Item or episode was added recently");
        }
        if (metric.LastPlayedAt.HasValue)
        {
            if (metric.LastPlayedAt > needed)
            {
                reasons.Add("Played within the inactivity window");
            }
        }
        else
        {
            if (!policy.IncludeNeverPlayed)
            {
                reasons.Add("Never-played items are excluded by this policy");
            }
            if (item.LatestAddedAt > now.AddDays(-policy.NeverPlayedAgeDays))
            {
                reasons.Add("Never-played item is too new");
            }
            if (metric.ProviderPlayCount > 0 || metric.Plays + metric.NativeHistoryPlays > 0)
            {
                reasons.Add("Recorded plays have no reliable last-played timestamp");
            }
        }
        if (metric.HasResumePosition)
        {
            reasons.Add("A viewer has an unfinished playback position");
        }
        if (policy.MaximumPlays.HasValue && Math.Max(metric.Plays + metric.NativeHistoryPlays, metric.ProviderPlayCount ?? 0) > policy.MaximumPlays)
        {
            reasons.Add("Play count exceeds the policy maximum");
        }
        if (policy.MinimumSizeBytes.HasValue && (item.EstimatedBytes is null || item.EstimatedBytes < policy.MinimumSizeBytes))
        {
            reasons.Add("Size is unknown or below the policy minimum");
        }
        return new CleanupCandidate(metric, reasons.Count == 0, [.. reasons]) { Warnings = historyAssessment.Warnings };
    }

    private static Dictionary<string, HashSet<string>> SourceAssetSets(CatalogTitle item, Dictionary<string, Connection> connections) =>
        item.Sources.ToDictionary(x => x.Id, source => item.Leaves.Where(x => x.ConnectionId == source.ConnectionId &&
            (item.Kind == MediaKind.Movie ? x.Id == source.Id : x.SeriesExternalId == source.ExternalId))
            .SelectMany(x => x.Files).Select(x => AssetIdentity.Key(connections[source.ConnectionId], x, out _)).ToHashSet());

    /// <summary>Saves a draft for the exact eligible title selection and captures its physical inventory.</summary>
    /// <param name="name">A display name or optional provider JSON property name.</param>
    /// <param name="policy">The administrator cleanup criteria, independent of safety checks.</param>
    /// <param name="keys">The exact logical title identifiers selected for a draft.</param>
    /// <param name="actor">The authenticated administrator name or background operation actor.</param>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>The persisted unapproved plan, containing at most two hundred selected titles.</returns>
    public async Task<CleanupBatch> CreateAsync(string name, CleanupPolicy policy, string[] keys, string actor, CancellationToken ct)
    {
        Validate(policy);
        if (keys.Length is < 1 or > 200 || keys.Distinct().Count() != keys.Length)
        {
            throw new ReportingException("Select between 1 and 200 distinct items per batch.");
        }
        using var lease = await _gate.EnterAsync(ct).ConfigureAwait(false);
        var candidates = await PreviewAsync(policy, ct).ConfigureAwait(false);
        var selected = keys.Select(k => candidates.FirstOrDefault(x => x.Metrics.Item.Key == k) ??
            throw new ReportingException("A selected item no longer matches the policy.", 409)).ToArray();
        if (selected.Any(x => !x.Eligible))
        {
            throw new ReportingException("Some selected items are protected or ineligible. Refresh the preview.", 409);
        }
        var batch = new CleanupBatch
        {
            Name = string.IsNullOrWhiteSpace(name) ? "Library cleanup " + DateTimeOffset.UtcNow.ToString("yyyy-MM-dd") : name[..Math.Min(name.Length, 160)],
            Policy = policy,
            CreatedAt = DateTimeOffset.UtcNow,
            CreatedBy = actor,
            Revision = 1,
            Targets =
            [
                .. selected.Select(x => new CleanupTarget
                {
                    ItemKey = x.Metrics.Item.Key,
                    Title = x.Metrics.Item.Title,
                    Fingerprint = x.Metrics.Item.Fingerprint,
                    SourceItemIds = [.. x.Metrics.Item.Sources.Select(s => s.Id)],
                    AssetKeys = x.Metrics.Item.AssetKeys,
                    EstimatedBytes = x.Metrics.Item.EstimatedBytes,
                    Reason = x.Metrics.LastPlayedAt is DateTimeOffset played ? "Last played " + played.ToString("yyyy-MM-dd") : "No recorded plays in imported history"
                })
            ]
        };
        await _store.WriteAsync(batch, ct).ConfigureAwait(false);
        await AuditAsync(actor, "batch.created", batch.Id, ct).ConfigureAwait(false);
        return batch;
    }

    /// <summary>Revalidates the draft and captures recipients and the current notice duration.</summary>
    /// <param name="id">The stable identifier of the document or cleanup plan.</param>
    /// <param name="actor">The authenticated administrator name or background operation actor.</param>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>The approved plan with unchanged reviewed item fingerprints.</returns>
    public async Task<CleanupBatch> ApproveAsync(string id, string actor, CancellationToken ct)
    {
        using var lease = await _gate.EnterAsync(ct).ConfigureAwait(false);
        var batch = await RequiredAsync(id, ct).ConfigureAwait(false);
        if (batch.Status != BatchStatus.Draft)
        {
            throw new ReportingException("Only a draft batch can be approved.", 409);
        }
        var preview = await PreviewAsync(batch.Policy, ct).ConfigureAwait(false);
        foreach (var target in batch.Targets)
        {
            var candidate = preview.FirstOrDefault(x => x.Metrics.Item.Key == target.ItemKey);
            if (candidate is null || !candidate.Eligible || candidate.Metrics.Item.Fingerprint != target.Fingerprint)
            {
                throw new ReportingException("The batch changed or contains an ineligible item. Create a new preview.", 409);
            }
        }
        var settings = await _store.ReadAsync<AppSettings>("settings", ct).ConfigureAwait(false) ?? new();
        batch.ApprovedAt = DateTimeOffset.UtcNow;
        batch.ApprovedBy = actor;
        batch.Status = BatchStatus.Approved;
        batch.NoticeDays = settings.NoticeDays;
        batch.DeleteAfter = batch.ApprovedAt.Value.AddDays(settings.NoticeDays);
        batch.NoticeRecipientIds =
        [
            .. (await _store.ReadAllAsync<Person>(ct).ConfigureAwait(false))
            .Where(x => x.MergedIntoId is null && x.ReportEnabled && x.LibraryAccessConfirmed).Select(x => x.Id)
        ];
        if (!settings.RequireNotices)
        {
            batch.NoticesCompletedAt = batch.ApprovedAt;
        }
        await _store.WriteAsync(batch, ct).ConfigureAwait(false);
        await AuditAsync(actor, "batch.approved", batch.Id, ct).ConfigureAwait(false);
        return batch;
    }

    /// <summary>Records explicit external notice confirmation and starts the captured waiting period.</summary>
    /// <param name="id">The stable identifier of the document or cleanup plan.</param>
    /// <param name="actor">The authenticated administrator name or background operation actor.</param>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>The approved plan with its earliest permitted deletion time.</returns>
    public async Task<CleanupBatch> ConfirmNoticesAsync(string id, string actor, CancellationToken ct)
    {
        using var lease = await _gate.EnterAsync(ct).ConfigureAwait(false);
        var batch = await RequiredAsync(id, ct).ConfigureAwait(false);
        if (batch.Status != BatchStatus.Approved)
        {
            throw new ReportingException("Approve this batch before confirming notices.", 409);
        }
        batch.NoticesCompletedAt ??= DateTimeOffset.UtcNow;
        batch.DeleteAfter = batch.NoticesCompletedAt.Value.AddDays(batch.NoticeDays);
        await _store.WriteAsync(batch, ct).ConfigureAwait(false);
        await AuditAsync(actor, "batch.notices.manually-confirmed", batch.Id, ct).ConfigureAwait(false);
        return batch;
    }

    /// <summary>Refreshes evidence and inventory before each deletion and persists uncertainty before provider calls.</summary>
    /// <param name="id">The stable identifier of the document or cleanup plan.</param>
    /// <param name="actor">The authenticated administrator name or background operation actor.</param>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>A task that completes when the operation finishes.</returns>
    public async Task ExecuteAsync(string id, string actor, CancellationToken ct)
    {
        using var lease = await _gate.EnterAsync(ct).ConfigureAwait(false);
        var batch = await RequiredAsync(id, ct).ConfigureAwait(false);
        if (batch.Status != BatchStatus.Approved || batch.NoticesCompletedAt is null || batch.DeleteAfter is null || batch.DeleteAfter > DateTimeOffset.UtcNow)
        {
            throw new ReportingException("The batch must be approved, notices confirmed, and its notice period complete.", 409);
        }
        await _sync.RefreshUnlockedAsync(ct, actor, "cleanup").ConfigureAwait(false);
        batch.Status = BatchStatus.Executing;
        await _store.WriteAsync(batch, ct).ConfigureAwait(false);
        try
        {
            await AuditAsync(actor, "batch.execution.started", id, ct).ConfigureAwait(false);
            foreach (var target in batch.Targets.Where(x => x.Status == TargetStatus.Pending))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    await ExecuteTargetAsync(batch, target, actor, ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    if (ex is ReportingException)
                    {
                        _logger.LogWarning(await _diagnostics.SanitizeAsync(ex, ct).ConfigureAwait(false),
                            "Cleanup target {ItemKey} in batch {BatchId} could not be deleted.", target.ItemKey, batch.Id);
                    }
                    // Record ambiguous irreversible outcomes, then propagate defects and caller cancellation.
                    target.Status = target.AttemptedAt is not null ? TargetStatus.Uncertain :
                        ex is ReportingException ? TargetStatus.Skipped : TargetStatus.Failed;
                    target.Result = ex is ReportingException ? ex.Message :
                        "Deletion stopped unexpectedly. Verify the media server before creating another batch.";
                    await _store.WriteAsync(batch, CancellationToken.None).ConfigureAwait(false);
                    await AuditAsync(actor, "media." + target.Status.ToString().ToLowerInvariant(),
                        id + ": " + target.Title, CancellationToken.None).ConfigureAwait(false);
                    if (ex is not ReportingException)
                    {
                        throw;
                    }
                }
                await _store.WriteAsync(batch, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            foreach (var pending in batch.Targets.Where(x => x.Status == TargetStatus.Pending))
            {
                pending.Status = TargetStatus.Skipped;
                pending.Result = "Execution stopped before this deletion. Create a fresh batch to review it again.";
            }
            batch.Status = BatchStatus.Completed;
            await _store.WriteAsync(batch, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async Task ExecuteTargetAsync(CleanupBatch batch, CleanupTarget target, string actor, CancellationToken ct)
    {
        var snapshot = await _catalog.ReadAsync(ct).ConfigureAwait(false);
        var title = snapshot.Titles.FirstOrDefault(x => x.Key == target.ItemKey) ??
            throw new ReportingException("Item is no longer available.", 409);
        await RefreshDeletionEvidenceAsync(title, snapshot, ct).ConfigureAwait(false);
        snapshot = await _catalog.ReadAsync(ct).ConfigureAwait(false);
        var settings = await _store.ReadAsync<AppSettings>("settings", ct).ConfigureAwait(false) ?? new();
        var candidate = Evaluate(snapshot, settings, batch.Policy,
            await _store.ReadAllAsync<KeepRequest>(ct).ConfigureAwait(false), DateTimeOffset.UtcNow,
            await UncertainKeysAsync(ct).ConfigureAwait(false)).FirstOrDefault(x => x.Metrics.Item.Key == target.ItemKey);
        if (candidate is null || !candidate.Eligible || candidate.Metrics.Item.Fingerprint != target.Fingerprint)
        {
            throw new ReportingException("Item changed or no longer qualifies: " +
                string.Join("; ", candidate?.Reasons ?? ["missing item"]), 409);
        }
        title = candidate.Metrics.Item;
        await VerifyInactiveAsync(title, snapshot, ct).ConfigureAwait(false);
        await DeleteTitleAsync(batch, target, title, snapshot, actor, ct).ConfigureAwait(false);
    }

    private async Task RefreshDeletionEvidenceAsync(CatalogTitle title, LibrarySnapshot snapshot, CancellationToken ct)
    {
        if (_runtime.DemoMode)
        {
            return;
        }
        foreach (var source in title.Sources)
        {
            var c = snapshot.Connections.First(x => x.Id == source.ConnectionId);
            var adapter = _sync.Adapter(c);
            var verified = await ProviderOperations.ExecuteAsync(() => adapter.ReadForDeletionAsync(c, source, ct), ct).ConfigureAwait(false);
            var originals = snapshot.Sources.ToDictionary(x => x.Id);
            foreach (var item in verified)
            {
                item.FirstObservedAt = originals.GetValueOrDefault(item.Id)?.FirstObservedAt ?? DateTimeOffset.UtcNow;
                item.PosterImage ??= originals.GetValueOrDefault(item.Id)?.PosterImage;
                item.LastObservedAt = DateTimeOffset.UtcNow;
            }
            var ids = verified.Select(x => x.Id).ToHashSet();
            var removed = title.Leaves.Where(x => x.ConnectionId == c.Id && !ids.Contains(x.Id));
            await _store.CommitAsync(verified.Select(ModelJson.Change)
                .Concat(removed.Select(x => ModelJson.Change(x with { Available = false }))), ct).ConfigureAwait(false);
            var usage = await ProviderOperations.ExecuteAsync(() => adapter.ReadUsageForDeletionAsync(c, source, ct), ct).ConfigureAwait(false);
            await _store.CommitAsync(usage.Events.Select(ModelJson.Change).Concat(usage.Counters.Select(ModelJson.Change)), ct).ConfigureAwait(false);
        }
    }

    private async Task VerifyInactiveAsync(CatalogTitle title, LibrarySnapshot snapshot, CancellationToken ct)
    {
        if (_runtime.DemoMode)
        {
            return;
        }
        foreach (var c in snapshot.Connections.Where(x => title.Sources.Any(s => s.ConnectionId == x.Id)))
        {
            var adapter = _sync.Adapter(c);
            var active = await ProviderOperations.ExecuteAsync(() => adapter.ActiveAsync(c, ct), ct).ConfigureAwait(false);
            var ids = title.Leaves.Concat(title.Sources).Where(x => x.ConnectionId == c.Id).Select(x => x.ExternalId).ToHashSet();
            if (active.Any(x => ids.Contains(x.ExternalItemId)))
            {
                throw new ReportingException("An item in this title is currently playing.", 409);
            }
        }
    }

    private async Task DeleteTitleAsync(CleanupBatch batch, CleanupTarget target, CatalogTitle title,
        LibrarySnapshot snapshot, string actor, CancellationToken ct)
    {
        var sets = SourceAssetSets(title, snapshot.Connections.ToDictionary(x => x.Id));
        var owners = title.Sources.GroupBy(x => string.Join('|', sets[x.Id].Order())).Select(x => x.First()).ToArray();
        foreach (var owner in owners)
        {
            var c = snapshot.Connections.First(x => x.Id == owner.ConnectionId);
            if (!_runtime.DemoMode && c.UnmonitorBeforeDelete)
            {
                var managerKind = title.Kind == MediaKind.Movie ? ProviderKind.Radarr : ProviderKind.Sonarr;
                var managers = snapshot.Connections.Where(x => x.Enabled && x.Kind == managerKind && x.MediaServerConnectionId == c.Id).ToArray();
                if (managers.Length != 1)
                {
                    throw new ReportingException($"Configure exactly one associated {managerKind} connection before unmonitoring.");
                }
                var manager = managers[0];
                var managerAdapter = _sync.Adapter(manager);
                await ProviderOperations.ExecuteAsync(() => managerAdapter.UnmonitorAsync(manager, owner, ct), ct).ConfigureAwait(false);
                await AuditAsync(actor, "media.unmonitored", managerKind + ": " + target.Title, ct).ConfigureAwait(false);
            }
            // Persist the intent BEFORE making an irreversible provider call.
            target.Status = TargetStatus.Uncertain;
            target.AttemptedAt = DateTimeOffset.UtcNow;
            target.Result = "Deletion was started; verify the provider before any retry.";
            await _store.WriteAsync(batch, ct).ConfigureAwait(false);
            if (!_runtime.DemoMode)
            {
                var adapter = _sync.Adapter(c);
                await ProviderOperations.ExecuteAsync(() => adapter.DeleteAsync(c, owner, ct), ct).ConfigureAwait(false);
            }
            target.DeletedSourceItemIds = [.. target.DeletedSourceItemIds, owner.Id];
            await _store.WriteAsync(batch, ct).ConfigureAwait(false);
        }
        target.Status = TargetStatus.Deleted;
        target.Result = _runtime.DemoMode ? "Simulated deletion in demo data." : "Provider accepted deletion. Shared files were submitted once.";
        await _store.WriteManyAsync(title.Sources.Concat(title.Leaves).DistinctBy(x => x.Id)
            .Select(x => x with { Available = false }), ct).ConfigureAwait(false);
        await AuditAsync(actor, "media.deleted", batch.Id + ": " + target.Title, ct).ConfigureAwait(false);
    }

    /// <summary>Marks interrupted pending targets skipped while retaining ambiguous irreversible outcomes.</summary>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>A task that completes when the operation finishes.</returns>
    public async Task RecoverAsync(CancellationToken ct)
    {
        foreach (var batch in (await _store.ReadAllAsync<CleanupBatch>(ct).ConfigureAwait(false)).Where(x => x.Status == BatchStatus.Executing))
        {
            foreach (var target in batch.Targets.Where(x => x.Status == TargetStatus.Pending))
            {
                target.Status = TargetStatus.Skipped;
                target.Result = "Application stopped before this deletion. Create a fresh batch to review it again.";
            }
            batch.Status = BatchStatus.Completed;
            await _store.WriteAsync(batch, ct).ConfigureAwait(false);
        }
    }

    private async Task<HashSet<string>> UncertainKeysAsync(CancellationToken ct) =>
        [.. (await _store.ReadAllAsync<CleanupBatch>(ct).ConfigureAwait(false)).SelectMany(x => x.Targets).Where(x => x.Status == TargetStatus.Uncertain).Select(x => x.ItemKey)];

    /// <summary>Records an administrator&apos;s independently verified outcome without automatically retrying deletion.</summary>
    /// <param name="batchId">The cleanup plan containing the title or recipient notice.</param>
    /// <param name="itemKey">The stable logical-title key within the reviewed cleanup plan.</param>
    /// <param name="deleted">Whether independent inspection confirmed files were removed.</param>
    /// <param name="actor">The authenticated administrator name or background operation actor.</param>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>A task that completes when the operation finishes.</returns>
    public async Task ResolveAsync(string batchId, string itemKey, bool deleted, string actor, CancellationToken ct)
    {
        using var lease = await _gate.EnterAsync(ct).ConfigureAwait(false);
        var batch = await RequiredAsync(batchId, ct).ConfigureAwait(false);
        var target = batch.Targets.SingleOrDefault(x => x.ItemKey == itemKey) ?? throw new ReportingException("Target not found.", 404);
        if (batch.Status == BatchStatus.Executing || target.Status != TargetStatus.Uncertain)
        {
            throw new ReportingException("Only an uncertain outcome from a finished batch can be resolved.", 409);
        }
        target.Status = deleted ? TargetStatus.Deleted : TargetStatus.Skipped;
        target.Result = deleted ? "Administrator verified that the files were removed." : "Administrator verified that the files remain; a new reviewed batch is required for any retry.";
        await _store.WriteAsync(batch, ct).ConfigureAwait(false);
        await AuditAsync(actor, "media.outcome.verified", batchId + ": " + target.Title + ": " + target.Result, ct).ConfigureAwait(false);
    }

    /// <summary>Loads a persisted cleanup plan or reports a user-safe not-found error.</summary>
    /// <param name="id">The stable identifier of the document or cleanup plan.</param>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>The requested cleanup plan.</returns>
    public async Task<CleanupBatch> RequiredAsync(string id, CancellationToken ct) =>
        await _store.ReadAsync<CleanupBatch>(id, ct).ConfigureAwait(false) ?? throw new ReportingException("Batch not found.", 404);

    /// <summary>Persists a credential-safe, structured workflow audit event.</summary>
    /// <param name="actor">The authenticated administrator name or background operation actor.</param>
    /// <param name="action">The structured audit action identifier.</param>
    /// <param name="detail">A credential-safe operation description.</param>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>A task that completes when the operation finishes.</returns>
    public Task AuditAsync(string actor, string action, string detail, CancellationToken ct = default) =>
        _store.WriteAsync(new AuditEntry { At = DateTimeOffset.UtcNow, Actor = actor, Action = action, Detail = detail }, ct);
}
