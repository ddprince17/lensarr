using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;
using Microsoft.Extensions.Logging;

namespace DavidHome.Lensarr.Core;

/// <summary>Implements preview, final-authorized execution, fresh checks and recoverable deletion outcomes.</summary>
/// <param name="store">Transactional application document persistence.</param>
/// <param name="catalog">Logical catalog reconciliation and snapshot access.</param>
/// <param name="analytics">Deduplicated catalog and canonical-person statistics.</param>
/// <param name="sync">Complete provider synchronization and live session sampling.</param>
/// <param name="gate">The shared gate that serializes operations affecting cleanup decisions.</param>
/// <param name="runtime">Immutable flags identifying an isolated demo or production runtime.</param>
/// <param name="logger">Reports handled operation failures with their original diagnostic evidence.</param>
/// <param name="diagnostics">Removes saved credentials before logging.</param>
/// <param name="coordinator">Arbitrates cancellation acceptance and side-effect claims.</param>
/// <param name="clock">The controllable workflow clock.</param>
/// <param name="reviews">Immutable captured manifests loaded only in background execution.</param>
/// <param name="ownership">Indexed exact-scope ownership and atomic creation.</param>
public sealed class CleanupService(IReportingStore store, CatalogService catalog, AnalyticsService analytics,
    SyncService sync, OperationGate gate, ReportingRuntime runtime, ILogger<CleanupService> logger, IExceptionDiagnostics diagnostics, CleanupCoordinator coordinator, TimeProvider clock, ICleanupReviewStore reviews, ICleanupPlanOwnership ownership)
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
        return await OwnershipAsync(Evaluate(snapshot, settings, policy, await _store.ReadAllAsync<KeepRequest>(ct).ConfigureAwait(false), clock.GetUtcNow(), await UncertainKeysAsync(ct).ConfigureAwait(false)), ct, catalog: new CatalogSnapshot(snapshot.Connections, snapshot.Sources, snapshot.Titles, snapshot.Identities), libraryIds: policy.LibraryIds).ConfigureAwait(false);
    }

    /// <summary>Evaluates exact whole-title or finite TV scopes against leaf activity and inherited safeguards.</summary>
    public Task<CleanupCandidate[]> PreviewSelectionsAsync(CleanupPolicy policy, string[] keys, CancellationToken ct)
    {
        return PreviewSelectionsCoreAsync(policy, keys, ct, null);
    }

    internal Task<CleanupCandidate[]> PreviewCurrentPlanAsync(CleanupBatch batch, CancellationToken ct)
    {
        return PreviewSelectionsCoreAsync(batch.Policy, batch.Targets.Select(target => target.ItemKey).ToArray(), ct, batch);
    }

    private async Task<CleanupCandidate[]> PreviewSelectionsCoreAsync(CleanupPolicy policy, string[] keys, CancellationToken ct, CleanupBatch? currentPlan)
    {
        Validate(policy);
        var snapshot = await _catalog.ReadAsync(ct).ConfigureAwait(false);
        var settings = await _store.ReadAsync<AppSettings>("settings", ct).ConfigureAwait(false) ?? new();
        return await OwnershipAsync(EvaluateSelections(snapshot, settings, policy, keys, await _store.ReadAllAsync<KeepRequest>(ct).ConfigureAwait(false),
            clock.GetUtcNow(), await UncertainKeysAsync(ct).ConfigureAwait(false)), ct, currentPlan).ConfigureAwait(false);
    }

    private async Task<CleanupCandidate[]> OwnershipAsync(CleanupCandidate[] candidates, CancellationToken ct, CleanupBatch? currentPlan = null, CatalogSnapshot? catalog = null, string[]? libraryIds = null)
    {
        var conflicts = new Dictionary<string, CleanupPlanConflict>(StringComparer.Ordinal);
        foreach (var group in candidates.Chunk(200))
        {
            foreach (var conflict in await ownership.CheckAsync(group.Select(candidate => catalog is not null && libraryIds is { Length: > 0 }
                ? CleanupScopes.Resolve(catalog, candidate.Metrics.Item.Key, libraryIds) : candidate.Metrics.Item).ToArray(), ct, currentPlan).ConfigureAwait(false))
            {
                conflicts[conflict.ItemKey] = conflict;
            }
        }
        return candidates.Select(candidate => conflicts.TryGetValue(candidate.Metrics.Item.Key, out var conflict)
            ? candidate with
            {
                Eligible = false,
                ActivePlan = conflict,
                Reasons = [.. candidate.Reasons,
                conflict.IndexReady ? "This scope already belongs to an active cleanup plan." : "Existing plan ownership is still being indexed."]
            }
            : candidate).ToArray();
    }

    /// <summary>Uses selected leaf evidence without borrowing aggregate series counts or timestamps.</summary>
    public CleanupCandidate[] EvaluateSelections(LibrarySnapshot snapshot, AppSettings settings, CleanupPolicy policy,
        string[] keys, IEnumerable<KeepRequest> keeps, DateTimeOffset now, HashSet<string>? uncertain = null)
    {
        var catalog = new CatalogSnapshot(snapshot.Connections, snapshot.Sources, snapshot.Titles, snapshot.Identities);
        var duplicates = snapshot.Titles.SelectMany(title => title.AssetKeys.Concat(title.FileReferenceKeys).Select(asset => (asset, title.Key)))
            .GroupBy(pair => pair.asset).Where(group => group.Select(pair => pair.Key).Distinct().Count() > 1).Select(group => group.Key).ToHashSet();
        var result = new List<CleanupCandidate>();
        var ancestorPolicies = new Dictionary<string, CleanupEligibility>();
        foreach (var key in keys)
        {
            if (!snapshot.Titles.Any(title => title.Key == CleanupScopes.ParentKey(key)))
            {
                continue;
            }
            var scope = CleanupScopes.Resolve(catalog, key, policy.LibraryIds);
            if (scope.ScopeKind == CleanupScopeKind.Season && scope.ScopeReasons.Length == 0)
            {
                var root = snapshot.Titles.Single(title => title.Key == scope.ParentTitleKey);
                var blocked = new List<string>();
                foreach (var group in scope.Leaves.GroupBy(leaf => (leaf.SeasonNumber, leaf.EpisodeNumber)))
                {
                    var child = CleanupScopes.Build(root, scope.ParentSources, group.ToArray(), snapshot.Connections,
                        CleanupScopeKind.Episode, group.Key.SeasonNumber, group.Key.EpisodeNumber);
                    // File closure is certified by the entire season; other leaf policy checks still apply independently.
                    child = child with { ScopeReasons = child.ScopeReasons.Where(reason => !reason.StartsWith("A selected file also", StringComparison.Ordinal)).ToArray() };
                    var childMetric = _analytics.Titles(CleanupScopes.ForMetrics(snapshot, child), settings, now).Single();
                    var decision = Assess(childMetric, snapshot.Connections, snapshot.Protections, settings, policy, keeps, now, duplicates, uncertain);
                    if (!decision.Eligible)
                    {
                        blocked.Add(CleanupScopes.Label(group.First()) + ": " + string.Join("; ", decision.Reasons));
                    }
                }
                scope = scope with { ScopeReasons = [.. scope.ScopeReasons, .. blocked] };
            }
            if (!policy.Kinds.Contains(scope.Kind))
            {
                scope = scope with { ScopeReasons = [.. scope.ScopeReasons, "This media kind is excluded by the captured policy."] };
            }
            var metric = _analytics.Titles(CleanupScopes.ForMetrics(snapshot, scope), settings, now).Single();
            var candidate = Assess(metric, snapshot.Connections, snapshot.Protections, settings, policy, keeps, now, duplicates, uncertain);
            candidate = candidate with { Eligibility = CleanupAncestorPolicies.Own(snapshot, scope, metric, _analytics, settings, policy, now) };
            result.Add(CleanupAncestorPolicies.Apply(candidate,
                CleanupAncestorPolicies.Evaluate(snapshot, catalog, scope, _analytics, settings, policy, now, ancestorPolicies)));
        }
        return [.. result];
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
        var duplicatedAssets = snapshot.Titles.SelectMany(x => x.AssetKeys.Concat(x.FileReferenceKeys).Select(a => (a, x.Key)))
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
        var reasons = item.ScopeReasons.ToList();
        metric.ProtectionReasons = ProtectionService.Reasons(item, protections, now);
        reasons.AddRange(metric.ProtectionReasons.Select(x => "Protected: " + x));
        if (uncertainKeys?.Any(key => CleanupScopes.Overlaps(item, key)) == true)
        {
            reasons.Add("A prior deletion outcome is uncertain; verify and resolve it before planning this title again");
        }
        if (pending.Any(key => CleanupScopes.Overlaps(item, key)))
        {
            reasons.Add("Pending keep request");
        }
        var needed = now.AddDays(-policy.InactiveDays);
        var historyWindow = metric.LastPlayedAt.HasValue ? needed : now.AddDays(-Math.Max(policy.InactiveDays, policy.NeverPlayedAgeDays));
        var historyAssessment = history.Evaluate(item, historyWindow);
        reasons.AddRange(historyAssessment.Reasons);
        if (!item.SharedAssetsVerified)
        {
            reasons.Add(item.AmbiguousFileNames ? "Several files have the same name for this movie or episode; review shared-media links or use path mappings" :
                "File identity is unverified or inconsistent; review shared-media links or storage mappings");
        }
        if (item.AssetKeys.Concat(item.FileReferenceKeys).Any(duplicatedAssets.Contains))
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
        var eligibility = CleanupPolicyRules.Evaluate(metric, policy, now);
        reasons.AddRange(eligibility.OwnReasons.Select(reason => reason.Message));
        return new CleanupCandidate(metric, reasons.Count == 0, [.. reasons]) { Warnings = historyAssessment.Warnings, Eligibility = eligibility };
    }

    private static Dictionary<string, HashSet<string>> SourceAssetSets(CatalogTitle item, Dictionary<string, Connection> connections) =>
        TitleAssetIdentity.SourceSets(item, connections);

    /// <summary>Saves a draft for the exact eligible title selection and captures its physical inventory.</summary>
    /// <param name="name">A display name or optional provider JSON property name.</param>
    /// <param name="policy">The administrator cleanup criteria, independent of safety checks.</param>
    /// <param name="keys">The exact logical title identifiers selected for a draft.</param>
    /// <param name="actor">The authenticated administrator name or background operation actor.</param>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <param name="expectedScopes">Observed finite inventory digests captured by the selection UI.</param>
    /// <returns>The persisted unapproved plan, containing at most two hundred selected titles.</returns>
    public async Task<CleanupBatch> CreateAsync(string name, CleanupPolicy policy, string[] keys, string actor, CancellationToken ct, IReadOnlyDictionary<string, string>? expectedScopes = null)
    {
        Validate(policy);
        if (keys.Length is < 1 or > 200 || keys.Distinct().Count() != keys.Length)
        {
            throw new ReportingException("Select between 1 and 200 distinct items per batch.");
        }
        using var lease = await _gate.EnterAsync(ct).ConfigureAwait(false);
        var candidates = await PreviewSelectionsAsync(policy, keys, ct).ConfigureAwait(false);
        var selected = keys.Select(k => candidates.FirstOrDefault(x => x.Metrics.Item.Key == k) ??
            throw new ReportingException("A selected item no longer matches the policy.", 409)).ToArray();
        var scopes = selected.Select(candidate => candidate.Metrics.Item).ToArray();
        if (expectedScopes is not null && scopes.Any(scope =>
            (!expectedScopes.TryGetValue(scope.Key, out var expected) || expected != scope.Fingerprint)))
        {
            throw new ReportingException("The selected inventory changed. Review the selection again; no new children were added to a plan.", 409);
        }
        if (scopes.Any(left => scopes.Any(right => left.Key != right.Key &&
            CleanupScopes.ParentKey(left.Key) == CleanupScopes.ParentKey(right.Key) && CleanupScopes.Intersects(left.Key, right.Key))) ||
            scopes.Where(scope => scope.ScopeKind != CleanupScopeKind.WholeTitle).Sum(scope => scope.EpisodeCount) > CleanupScopes.EpisodeLimit)
        {
            throw new ReportingException("Select non-overlapping scopes and at most 200 finite episodes. Remove a whole parent before choosing its children.");
        }
        if (selected.Any(candidate => candidate.ActivePlan is not null))
        {
            throw new ReportingException("Selected scopes are already planned or ownership is still being indexed. Refresh the preview.", 409)
            { CleanupPlans = selected.Select(candidate => candidate.ActivePlan).OfType<CleanupPlanConflict>().ToArray() };
        }
        if (selected.Any(x => !x.Eligible))
        {
            throw new ReportingException("Some selected items are protected or ineligible. Refresh the preview.", 409);
        }
        var defaults = await _store.ReadAsync<AppSettings>("settings", ct).ConfigureAwait(false) ?? new();
        var batch = new CleanupBatch
        {
            NoticeDays = defaults.NoticeDays,
            RequireNotices = defaults.RequireNotices,
            Name = string.IsNullOrWhiteSpace(name) ? "Library cleanup " + clock.GetUtcNow().ToString("yyyy-MM-dd") : name[..Math.Min(name.Length, 160)],
            Policy = policy,
            CreatedAt = clock.GetUtcNow(),
            CreatedBy = actor,
            Revision = 1,
            Targets =
            [
                .. selected.Select(x => new CleanupTarget
                {
                    ItemKey = x.Metrics.Item.Key,
                    ParentTitleKey = x.Metrics.Item.ParentTitleKey,
                    LibraryIds = x.Metrics.Item.LibraryIds,
                    ScopeKind = x.Metrics.Item.ScopeKind,
                    SeasonNumber = x.Metrics.Item.SeasonNumber,
                    EpisodeNumber = x.Metrics.Item.EpisodeNumber,
                    EpisodeSourceItemIds = [.. x.Metrics.Item.Leaves.Where(leaf => leaf.Kind == MediaKind.Episode).Select(leaf => leaf.Id).Order()],
                    EpisodeLabels = [.. x.Metrics.Item.Leaves.Where(leaf => leaf.Kind == MediaKind.Episode).OrderBy(leaf => leaf.SeasonNumber).ThenBy(leaf => leaf.EpisodeNumber).Select(leaf => CleanupScopes.Label(leaf)).Distinct()],
                    Title = x.Metrics.Item.Title,
                    Fingerprint = x.Metrics.Item.Fingerprint,
                    SourceItemIds = [.. x.Metrics.Item.Sources.Select(s => s.Id)],
                    AssetKeys = x.Metrics.Item.AssetKeys,
                    EstimatedBytes = x.Metrics.Item.EstimatedBytes,
                    Reason = x.Metrics.LastPlayedAt is DateTimeOffset played ? "Last played " + played.ToString("yyyy-MM-dd") : "No recorded plays in imported history"
                })
            ]
        };
        await ownership.CreateAsync(batch, scopes, actor, ct).ConfigureAwait(false);
        return batch;
    }

    /// <summary>Executes only a fresh administrator-confirmed action snapshot; timers cannot call this path.</summary>
    public async Task ExecuteAsync(string id, string actor, CancellationToken ct)
    {
        using var lease = await _gate.EnterAsync(ct).ConfigureAwait(false);
        var batch = await RequiredAsync(id, ct).ConfigureAwait(false);
        if (batch.Status == BatchStatus.Cancelled)
        {
            return;
        }
        if (batch.Status != BatchStatus.Queued || batch.ExecutionReviewId is null || batch.ExecutionConfirmedAt is null ||
            batch.NoticesCompletedAt is null || batch.DeleteAfter is null || batch.DeleteAfter > clock.GetUtcNow())
        {
            throw new ReportingException("A fresh final review and explicit deletion confirmation are required.", 409);
        }
        await NoticeRecipientSafety.EnsureAsync(_store, batch, ct, clock.GetUtcNow()).ConfigureAwait(false);
        var confirmedReview = await reviews.ManifestAsync(batch.Id, batch.ExecutionReviewId, batch.Revision, true, ct).ConfigureAwait(false);
        if (confirmedReview.Items.Length != batch.Targets.Count ||
            batch.Targets.Any(target => !confirmedReview.Items.Any(item => item.ItemKey == target.ItemKey &&
                (!item.Eligible || item.Fingerprint == target.Fingerprint))))
        {
            throw new ReportingException("The recorded final authorization does not match this plan. A fresh review is required.", 409);
        }
        var included = batch.Targets.Where(target => target.Status == TargetStatus.Pending &&
            confirmedReview.Items.Any(item => item.ItemKey == target.ItemKey && item.Eligible)).Select(target => new CatalogTitle
            {
                Key = target.ItemKey,
                ScopeKind = target.ScopeKind,
                SeasonNumber = target.SeasonNumber,
                EpisodeNumber = target.EpisodeNumber,
                LibraryIds = target.LibraryIds,
                AssetKeys = target.AssetKeys,
                Sources = target.SourceItemIds.Concat(target.EpisodeSourceItemIds).Distinct().Select(source => new SourceItem { Id = source }).ToArray()
            }).ToArray();
        if (included.Length > 0)
        {
            var conflicts = await ownership.CheckAsync(included, ct, batch).ConfigureAwait(false);
            if (conflicts.Length > 0)
            {
                throw new ReportingException("Existing plan ownership changed. Review the owning plans before executing this selection.", 409)
                { CleanupPlans = conflicts };
            }
        }
        foreach (var target in batch.Targets.Where(target => target.Status == TargetStatus.Pending))
        {
            var item = confirmedReview.Items.Single(item => item.ItemKey == target.ItemKey);
            target.ExecutionIncluded = item.Eligible;
            target.Actions = [.. item.Actions.Select(action => action with { })];
        }
        using (await coordinator.EnterAsync(id, ct).ConfigureAwait(false))
        {
            if (await IsCancellationRequestedAsync(batch, ct).ConfigureAwait(false))
            {
                batch.Status = BatchStatus.Cancelled;
                batch.FinishedAt = clock.GetUtcNow();
                await _store.WriteAsync(batch, ct).ConfigureAwait(false);
                return;
            }
            batch.Status = BatchStatus.Executing;
            await _store.WriteAsync(batch, ct).ConfigureAwait(false);
        }
        try
        {
            await _sync.RefreshUnlockedAsync(ct, actor, "cleanup").ConfigureAwait(false);
            await AuditAsync(actor, "batch.execution.started", id, ct).ConfigureAwait(false);
            foreach (var target in batch.Targets.Where(target => target.Status == TargetStatus.Pending))
            {
                ct.ThrowIfCancellationRequested();
                if (await IsCancellationRequestedAsync(batch, ct).ConfigureAwait(false))
                {
                    break;
                }
                try
                {
                    if (!target.ExecutionIncluded)
                    {
                        target.Status = TargetStatus.Skipped;
                        target.Result = "Retained by the final review. No provider operation was started.";
                        continue;
                    }
                    await ExecuteTargetAsync(batch, target, actor, ct).ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    if (exception is ReportingException)
                    {
                        _logger.LogWarning(await _diagnostics.SanitizeAsync(exception).ConfigureAwait(false),
                            "Cleanup target {ItemKey} in batch {BatchId} could not be deleted.", target.ItemKey, batch.Id);
                    }
                    target.Status = target.Actions.Any(action => action.Status == "uncertain") ? TargetStatus.Uncertain :
                        exception is ReportingException ? TargetStatus.Skipped : TargetStatus.Failed;
                    target.Result = exception is ReportingException ? exception.Message :
                        "Execution stopped unexpectedly. Verify the recorded provider operations before planning this title again.";
                    await _store.WriteAsync(batch, CancellationToken.None).ConfigureAwait(false);
                    await AuditAsync(actor, "media." + target.Status.ToString().ToLowerInvariant(),
                        id + ": " + target.Title, CancellationToken.None).ConfigureAwait(false);
                    if (exception is not ReportingException)
                    {
                        throw;
                    }
                }
                await _store.WriteAsync(batch, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            foreach (var action in batch.Targets.SelectMany(target => target.Actions).Where(action => action.Status == "pending"))
            {
                action.Status = "skipped";
                action.Result = "Execution stopped before this operation was started.";
            }
            foreach (var pending in batch.Targets.Where(target => target.Status == TargetStatus.Pending))
            {
                pending.Status = TargetStatus.Skipped;
                pending.Result = "Stopped before any provider operation for this title. Create a fresh plan to review it again.";
            }
            var cancellation = await _store.ReadAsync<CleanupCancellation>(id, CancellationToken.None).ConfigureAwait(false);
            batch.CancellationRequestedAt = cancellation?.Revision == batch.Revision ? cancellation.RequestedAt : null;
            batch.Status = batch.CancellationRequestedAt is null ? BatchStatus.Completed : BatchStatus.Cancelled;
            batch.FinishedAt = clock.GetUtcNow();
            await _store.WriteAsync(batch, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async Task ExecuteTargetAsync(CleanupBatch batch, CleanupTarget target, string actor, CancellationToken ct)
    {
        var snapshot = await _catalog.ReadAsync(ct).ConfigureAwait(false);
        var title = CleanupScopes.Resolve(new CatalogSnapshot(snapshot.Connections, snapshot.Sources, snapshot.Titles, snapshot.Identities), target.ItemKey, batch.Policy.LibraryIds);
        await RefreshDeletionEvidenceAsync(title, snapshot, ct).ConfigureAwait(false);
        if (await IsCancellationRequestedAsync(batch, ct).ConfigureAwait(false))
        {
            return;
        }
        snapshot = await _catalog.ReadAsync(ct).ConfigureAwait(false);
        var settings = await _store.ReadAsync<AppSettings>("settings", ct).ConfigureAwait(false) ?? new();
        var candidate = EvaluateSelections(snapshot, settings, batch.Policy, [target.ItemKey],
            await _store.ReadAllAsync<KeepRequest>(ct).ConfigureAwait(false), clock.GetUtcNow(),
            await UncertainKeysAsync(ct).ConfigureAwait(false)).FirstOrDefault(x => x.Metrics.Item.Key == target.ItemKey);
        if (candidate is null || !candidate.Eligible || candidate.Metrics.Item.Fingerprint != target.Fingerprint)
        {
            throw new ReportingException("Item changed or no longer qualifies: " +
                string.Join("; ", candidate?.Reasons ?? ["missing item"]), 409);
        }
        title = candidate.Metrics.Item;
        var actionReasons = new List<string>();
        var currentActions = await ActionsAsync(title, snapshot, actionReasons, ct).ConfigureAwait(false);
        if (actionReasons.Count > 0 || CleanupActions.Stamp(currentActions) != CleanupActions.Stamp(target.Actions))
        {
            throw new ReportingException("The configured deletion or monitoring operations changed after final review. Create a new reviewed plan.", 409);
        }
        await VerifyInactiveAsync(title, snapshot, ct).ConfigureAwait(false);
        await DeleteTitleAsync(batch, target, title, snapshot, actor, ct).ConfigureAwait(false);
    }

    /// <summary>Resolves exact finite manager addresses during review and rechecks them before execution.</summary>
    public async Task<CleanupAction[]> ActionsAsync(CatalogTitle title, LibrarySnapshot snapshot, List<string> reasons, CancellationToken ct)
    {
        var actions = CleanupActions.Build(title, snapshot, reasons);
        foreach (var action in actions.Where(action => action.Kind == "unmonitor" && title.ScopeKind != CleanupScopeKind.WholeTitle))
        {
            var connection = snapshot.Connections.Single(connection => connection.Id == action.ConnectionId);
            var parent = title.ParentSources.Single(source => source.Id == action.ParentSourceItemId);
            var episodes = title.Leaves.Where(leaf => action.AffectedSourceItemIds.Contains(leaf.Id)).ToArray();
            if (_runtime.DemoMode)
            {
                reasons.Add("Selective monitoring requires a verified Sonarr episode mapping; demo data does not contact providers.");
                continue;
            }
            if (_sync.Adapter(connection) is not IEpisodeMonitoringConnector selective)
            {
                reasons.Add("This associated manager cannot verify exact episode monitoring.");
                continue;
            }
            try
            {
                action.EpisodeMonitoring = await ProviderOperations.ExecuteAsync(() => selective.ReviewEpisodesAsync(connection, parent, episodes, ct), ct).ConfigureAwait(false);
            }
            catch (ReportingException exception)
            {
                reasons.Add("The associated Sonarr episode/file mapping could not be verified. Check the connection and refresh this review.");
                _logger.LogWarning(await _diagnostics.SanitizeAsync(exception).ConfigureAwait(false), "Episode mapping for {ScopeKey} on {ConnectionId} was not verified.", title.Key, connection.Id);
            }
        }
        return actions;
    }

    private async Task RefreshDeletionEvidenceAsync(CatalogTitle title, LibrarySnapshot snapshot, CancellationToken ct)
    {
        if (_runtime.DemoMode)
        {
            return;
        }
        foreach (var source in title.ScopeKind == CleanupScopeKind.WholeTitle ? title.Sources : title.ParentSources)
        {
            var c = snapshot.Connections.First(x => x.Id == source.ConnectionId);
            var adapter = _sync.Adapter(c);
            var verified = await ProviderOperations.ExecuteAsync(() => adapter.ReadForDeletionAsync(c, source, ct), ct).ConfigureAwait(false);
            var originals = snapshot.Sources.ToDictionary(x => x.Id);
            foreach (var item in verified)
            {
                item.FirstObservedAt = originals.GetValueOrDefault(item.Id)?.FirstObservedAt ?? clock.GetUtcNow();
                item.PosterImage ??= originals.GetValueOrDefault(item.Id)?.PosterImage;
                item.LastObservedAt = clock.GetUtcNow();
            }
            var ids = verified.Select(x => x.Id).ToHashSet();
            var removed = snapshot.Sources.Where(x => x.ConnectionId == c.Id &&
                (source.Kind == MediaKind.Movie ? x.Id == source.Id : x.SeriesExternalId == source.ExternalId) && !ids.Contains(x.Id));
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
            var ids = title.Leaves.Concat(title.Sources).Concat(title.ParentSources).Where(x => x.ConnectionId == c.Id).Select(x => x.ExternalId).ToHashSet();
            if (active.Any(x => ids.Contains(x.ExternalItemId)))
            {
                throw new ReportingException("An item in this title is currently playing.", 409);
            }
        }
    }

    private async Task DeleteTitleAsync(CleanupBatch batch, CleanupTarget target, CatalogTitle title,
        LibrarySnapshot snapshot, string actor, CancellationToken ct)
    {
        foreach (var action in target.Actions)
        {
            var source = title.Sources.Single(source => source.Id == action.SourceItemId);
            var connection = snapshot.Connections.Single(connection => connection.Id == action.ConnectionId);
            var adapter = _runtime.DemoMode ? null : _sync.Adapter(connection);
            using (await coordinator.EnterAsync(batch.Id, ct).ConfigureAwait(false))
            {
                if (await IsCancellationRequestedAsync(batch, ct).ConfigureAwait(false))
                {
                    return;
                }
                action.Status = "uncertain";
                action.AttemptedAt = clock.GetUtcNow();
                action.Result = "Operation claimed. Its outcome requires verification if the application or connection stops.";
                target.Status = TargetStatus.Uncertain;
                target.AttemptedAt ??= action.AttemptedAt;
                target.Result = action.Kind == "unmonitor" ? "Monitoring change started; file deletion has not completed." : "File deletion started; verify the recorded operation before retrying.";
                await _store.WriteAsync(batch, ct).ConfigureAwait(false);
            }
            if (adapter is not null)
            {
                if (action.Kind == "unmonitor")
                {
                    if (action.EpisodeMonitoring is { } plan)
                    {
                        var parent = title.ParentSources.Single(item => item.Id == action.ParentSourceItemId);
                        var episodes = title.Leaves.Where(item => plan.SourceItemIds.Contains(item.Id)).ToArray();
                        if (adapter is not IEpisodeMonitoringConnector selective)
                        {
                            throw new ReportingException("This manager cannot apply exact episode monitoring.", 409);
                        }
                        await ProviderOperations.ExecuteAsync(() => selective.UnmonitorEpisodesAsync(connection, parent, episodes, plan, ct), ct).ConfigureAwait(false);
                    }
                    else
                    {
                        if (title.ScopeKind != CleanupScopeKind.WholeTitle)
                        {
                            throw new ReportingException("A finite scope requires reviewed episode monitoring addresses.", 409);
                        }
                        await ProviderOperations.ExecuteAsync(() => adapter.UnmonitorAsync(connection, source, ct), ct).ConfigureAwait(false);
                    }
                }
                else
                {
                    await ProviderOperations.ExecuteAsync(() => adapter.DeleteAsync(connection, source, ct), ct).ConfigureAwait(false);
                }
            }
            action.Status = "succeeded";
            action.Result = _runtime.DemoMode ? "Simulated in demo data." : "Provider confirmed this operation.";
            target.Status = TargetStatus.Skipped;
            target.Result = "Some provider operations completed. Remaining operations have not completed; inspect the individual outcomes.";
            if (action.Kind == "delete")
            {
                target.DeletedSourceItemIds = [.. target.DeletedSourceItemIds, source.Id];
                await _store.WriteManyAsync(snapshot.Sources.Where(item => action.AffectedSourceItemIds.Contains(item.Id))
                    .Select(item => item with { Available = false }), CancellationToken.None).ConfigureAwait(false);
            }
            await _store.WriteAsync(batch, CancellationToken.None).ConfigureAwait(false);
            await AuditAsync(actor, "media." + (action.Kind == "unmonitor" ? "unmonitored" : "deleted"),
                batch.Id + ": " + target.Title + ": " + connection.Name, CancellationToken.None).ConfigureAwait(false);
        }
        target.Status = TargetStatus.Deleted;
        target.Result = _runtime.DemoMode ? "Simulated cleanup in demo data." : "All reviewed provider operations completed. Shared files were submitted once.";
    }

    /// <summary>Marks interrupted pending targets skipped while retaining ambiguous irreversible outcomes.</summary>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>A task that completes when the operation finishes.</returns>
    public async Task RecoverAsync(CancellationToken ct)
    {
        foreach (var batch in (await _store.ReadAllAsync<CleanupBatch>(ct).ConfigureAwait(false)).Where(x => x.Status is BatchStatus.Executing or BatchStatus.Queued))
        {
            if (batch.Status == BatchStatus.Queued)
            {
                batch.Status = BatchStatus.Ready;
                batch.ExecutionReviewId = null;
                batch.ExecutionConfirmedAt = null;
                batch.ExecutionConfirmedBy = null;
                foreach (var target in batch.Targets)
                {
                    target.Actions = [];
                    target.ExecutionIncluded = false;
                }
                batch.WorkflowMessage = "The application restarted before execution. Review and confirm again; no execution was resumed.";
                await _store.WriteAsync(batch, ct).ConfigureAwait(false);
                continue;
            }
            foreach (var target in batch.Targets.Where(x => x.Status == TargetStatus.Pending))
            {
                target.Status = TargetStatus.Skipped;
                target.Result = "Application stopped before this deletion. Create a fresh batch to review it again.";
            }
            foreach (var action in batch.Targets.SelectMany(target => target.Actions).Where(action => action.Status == "pending"))
            {
                action.Status = "skipped";
                action.Result = "Application stopped before this operation was started. No operation was resumed.";
            }
            batch.Status = await IsCancellationRequestedAsync(batch, ct).ConfigureAwait(false) ? BatchStatus.Cancelled : BatchStatus.Completed;
            batch.FinishedAt = clock.GetUtcNow();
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
        if (target.Actions.Any(action => action.Kind == "unmonitor" && action.Status == "uncertain"))
        {
            throw new ReportingException("Verify the uncertain monitoring operation separately before resolving file outcomes.", 409);
        }
        foreach (var action in target.Actions.Where(action => action.Kind == "delete" && action.Status == "uncertain"))
        {
            action.Status = deleted ? "succeeded" : "skipped";
            action.Result = "Administrator independently verified this outcome.";
        }
        target.Status = deleted ? TargetStatus.Deleted : TargetStatus.Skipped;
        target.Result = deleted ? "Administrator verified that the files were removed." : "Administrator verified that the files remain; a new reviewed batch is required for any retry.";
        await _store.WriteAsync(batch, ct).ConfigureAwait(false);
        await AuditAsync(actor, "media.outcome.verified", batchId + ": " + target.Title + ": " + target.Result, ct).ConfigureAwait(false);
    }

    /// <summary>Resolves one uncertain provider operation without repeating it or hiding other unknown outcomes.</summary>
    public async Task ResolveActionAsync(string batchId, string itemKey, int index, bool applied, string actor, CancellationToken ct)
    {
        using var lease = await _gate.EnterAsync(ct).ConfigureAwait(false);
        var batch = await RequiredAsync(batchId, ct).ConfigureAwait(false);
        var target = batch.Targets.SingleOrDefault(target => target.ItemKey == itemKey) ?? throw new ReportingException("Title not found.", 404);
        if (batch.Status == BatchStatus.Executing || index < 0 || index >= target.Actions.Count || target.Actions[index].Status != "uncertain")
        {
            throw new ReportingException("Only an uncertain operation from a finished plan can be verified.", 409);
        }
        var action = target.Actions[index];
        action.Status = applied ? "succeeded" : "skipped";
        action.Result = applied ? "Administrator verified that this operation was applied." : "Administrator verified that this operation was not applied. No retry was started.";
        target.Status = target.Actions.Any(action => action.Status == "uncertain") ? TargetStatus.Uncertain :
            target.Actions.Where(action => action.Kind == "delete").All(action => action.Status == "succeeded") ? TargetStatus.Deleted : TargetStatus.Skipped;
        target.Result = "Administrator verification recorded. Individual monitoring and file outcomes are retained.";
        await _store.WriteAsync(batch, ct).ConfigureAwait(false);
        await AuditAsync(actor, "media.operation.verified", batchId + ": " + target.Title + ": " + action.Kind, ct).ConfigureAwait(false);
    }

    /// <summary>Loads a persisted cleanup plan or reports a user-safe not-found error.</summary>
    /// <param name="id">The stable identifier of the document or cleanup plan.</param>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>The requested cleanup plan.</returns>
    public async Task<CleanupBatch> RequiredAsync(string id, CancellationToken ct)
    {
        var batch = await _store.ReadAsync<CleanupBatch>(id, ct).ConfigureAwait(false) ?? throw new ReportingException("Plan not found.", 404);
        var cancellation = await _store.ReadAsync<CleanupCancellation>(id, ct).ConfigureAwait(false);
        if (cancellation?.Revision == batch.Revision)
        {
            batch.CancellationRequestedAt = cancellation.RequestedAt;
            batch.CancelledBy = cancellation.RequestedBy;
            if (batch.Status is not (BatchStatus.Executing or BatchStatus.Completed))
            {
                batch.Status = BatchStatus.Cancelled;
            }
        }
        return batch;
    }

    /// <summary>Checks the independent durable stop request without relying on a stale batch snapshot.</summary>
    public async Task<bool> IsCancellationRequestedAsync(CleanupBatch batch, CancellationToken ct)
    {
        var cancellation = await _store.ReadAsync<CleanupCancellation>(batch.Id, ct).ConfigureAwait(false);
        return cancellation?.Revision == batch.Revision;
    }

    /// <summary>Rejects a transition or side-effect claim when cancellation has already won.</summary>
    public async Task ThrowIfCancelledAsync(CleanupBatch batch, CancellationToken ct)
    {
        if (await IsCancellationRequestedAsync(batch, ct).ConfigureAwait(false))
        {
            throw new ReportingException("This plan was cancelled. No further operations may start.", 409);
        }
    }

    /// <summary>Persists a credential-safe, structured workflow audit event.</summary>
    /// <param name="actor">The authenticated administrator name or background operation actor.</param>
    /// <param name="action">The structured audit action identifier.</param>
    /// <param name="detail">A credential-safe operation description.</param>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>A task that completes when the operation finishes.</returns>
    public Task AuditAsync(string actor, string action, string detail, CancellationToken ct = default) =>
        _store.WriteAsync(new AuditEntry { At = clock.GetUtcNow(), Actor = actor, Action = action, Detail = detail }, ct);
}
