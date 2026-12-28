using System.Diagnostics;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;
using Microsoft.Extensions.Logging;

namespace DavidHome.Lensarr.Core;

/// <summary>Imports complete provider snapshots and samples conservative future playback activity.</summary>
/// <param name="store">Transactional application document persistence.</param>
/// <param name="catalog">Logical catalog reconciliation and snapshot access.</param>
/// <param name="gate">The shared gate that serializes operations affecting cleanup decisions.</param>
/// <param name="connectors">The configured platform adapters, unique by provider kind.</param>
/// <param name="runtime">Immutable flags identifying an isolated demo or production runtime.</param>
/// <param name="status">Shared synchronization activity visible across service scopes.</param>
/// <param name="history">Bounded import diagnostic history and retention.</param>
/// <param name="logger">Reports recoverable live-observation failures.</param>
/// <param name="diagnostics">Removes provider credentials before logging.</param>
/// <param name="artwork">Optional image import when a persistent artwork cache is configured.</param>
/// <param name="clock">The authoritative clock used to invalidate captured personal identities.</param>
public sealed class SyncService(IReportingStore store, CatalogService catalog, OperationGate gate,
    IEnumerable<IPlatformConnector> connectors, ReportingRuntime runtime, SyncStatus status, SyncHistoryService history, ILogger<SyncService> logger, IExceptionDiagnostics diagnostics, ArtworkSyncService? artwork = null, TimeProvider? clock = null)
{
    private readonly ILogger<SyncService> _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    private readonly IExceptionDiagnostics _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
    private readonly IReportingStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly CatalogService _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
    private readonly OperationGate _gate = gate ?? throw new ArgumentNullException(nameof(gate));
    private readonly ReportingRuntime _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
    private readonly SyncStatus _status = status ?? throw new ArgumentNullException(nameof(status));
    private readonly SyncHistoryService _history = history ?? throw new ArgumentNullException(nameof(history));
    private readonly Dictionary<ProviderKind, IPlatformConnector> adapters =
        (connectors ?? throw new ArgumentNullException(nameof(connectors))).ToDictionary(x => x.Kind);
    /// <summary>Whether a synchronization is running in any application scope.</summary>
    public bool Running => _status.Running;

    /// <summary>Resolves the registered platform adapter for this configured connection.</summary>
    /// <param name="c">The configured source connection with its upstream identity and credentials.</param>
    /// <returns>The adapter for the provider, or a domain error when unsupported.</returns>
    public IPlatformConnector Adapter(Connection c) => adapters.GetValueOrDefault(c.Kind) ??
        throw new ReportingException("Unsupported platform.");

    // A probe must never advance the full-import checkpoint or clear an existing sync failure.
    internal async Task VerifyCleanupServerAsync(Connection connection, CancellationToken ct)
    {
        if (_runtime.DemoMode)
        {
            return;
        }
        var probe = await ProviderOperations.ExecuteAsync(() => Adapter(connection).ProbeAsync(connection, ct), ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(connection.ServerIdentity) || connection.ServerIdentity != probe.ServerIdentity)
        {
            throw new ReportingException("The connected server identity could not be verified. Check the original server and sync before cleanup.", 409);
        }
    }

    internal async Task<string?> CleanupReviewIssueAsync(Connection connection, string batchId, CancellationToken ct)
    {
        try
        {
            await VerifyCleanupServerAsync(connection, ct).ConfigureAwait(false);
            return null;
        }
        catch (ReportingException exception)
        {
            _logger.LogWarning(_diagnostics.Sanitize(exception, connection),
                "Could not verify media server {ConnectionId} for cleanup review {BatchId}.", connection.Id, batchId);
            return $"Could not verify {connection.Kind} server {connection.Name}. Check its identity and credentials, then refresh the review.";
        }
    }

    /// <summary>Serializes complete imports and persists source health without replacing failed snapshots.</summary>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <param name="actor">The authenticated administrator or scheduler requesting the import.</param>
    /// <param name="trigger">The manual, scheduled or cleanup trigger.</param>
    /// <param name="queueId">The optional request registration whose waiting status ends after import records are persisted.</param>
    /// <returns>A task that completes when the operation finishes.</returns>
    public async Task RefreshAsync(CancellationToken ct = default, string actor = "scheduler", string trigger = "scheduled", string? queueId = null)
    {
        using var lease = await _gate.EnterImportAsync(ct).ConfigureAwait(false);
        await RefreshCoreAsync(ct, actor, trigger, queueId, lease).ConfigureAwait(false);
    }

    /// <summary>Imports complete snapshots when the caller already holds the shared operation gate.</summary>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <param name="actor">The authenticated administrator or scheduler requesting the import.</param>
    /// <param name="trigger">The manual, scheduled or cleanup trigger.</param>
    /// <param name="queueId">The optional request registration whose waiting status ends after import records are persisted.</param>
    /// <returns>A task that completes when the operation finishes.</returns>
    public Task RefreshUnlockedAsync(CancellationToken ct, string actor = "scheduler", string trigger = "scheduled", string? queueId = null) =>
        RefreshCoreAsync(ct, actor, trigger, queueId, null);

    private async Task RefreshCoreAsync(CancellationToken ct, string actor, string trigger, string? queueId, ImportOperationLease? importLease)
    {
        if (_runtime.DemoMode)
        {
            return;
        }
        var connections = (await _store.ReadAllAsync<Connection>(ct).ConfigureAwait(false)).Where(connection => connection.Enabled)
            .OrderBy(connection => connection.Kind is ProviderKind.Plex or ProviderKind.Jellyfin ? 0 : 1).ToArray();
        await RefreshConnectionsUnlockedAsync(connections, actor, trigger, ct, queueId, importLease).ConfigureAwait(false);
    }

    /// <summary>Imports one enabled connection while preserving the same serialization and diagnostics as a complete sync.</summary>
    /// <param name="id">The configured connection identifier.</param>
    /// <param name="actor">The authenticated administrator requesting the import.</param>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <param name="fullHistory">Whether to request all retained Plex history instead of the incremental overlap.</param>
    /// <param name="queueId">The optional request registration whose waiting status ends after import records are persisted.</param>
    /// <returns>A task that completes after this connection and the reporting catalog are refreshed.</returns>
    public async Task RefreshConnectionAsync(string id, string actor, CancellationToken ct, bool fullHistory = false, string? queueId = null)
    {
        if (_runtime.DemoMode)
        {
            return;
        }
        using var lease = await _gate.EnterImportAsync(ct).ConfigureAwait(false);
        var connection = await _store.ReadAsync<Connection>(id, ct).ConfigureAwait(false) ?? throw new ReportingException("Connection not found.", 404);
        if (!connection.Enabled)
        {
            throw new ReportingException("Enable this connection before importing it.");
        }
        if (fullHistory && connection.Kind != ProviderKind.Plex)
        {
            throw new ReportingException("A full-history rescan is available for Plex connections.");
        }
        await RefreshConnectionsUnlockedAsync([connection], actor, fullHistory ? "full-history" : "manual", ct, queueId, lease).ConfigureAwait(false);
    }

    private async Task RefreshConnectionsUnlockedAsync(Connection[] connections, string actor, string trigger, CancellationToken ct, string? queueId, ImportOperationLease? importLease)
    {
        _status.Started();
        var batchElapsed = Stopwatch.StartNew();
        SyncRun[] runs = [];
        var completed = false;
        var current = -1;
        try
        {
            runs = await _history.QueueAsync(connections, actor, trigger, ct).ConfigureAwait(false);
            _status.RequestStarted(queueId);
            for (var index = 0; index < connections.Length; index++)
            {
                current = index;
                _status.ConnectionStarted(connections[index].Id);
                runs[index] = await RefreshConnectionUnlockedAsync(connections[index], runs[index], ct, importLease).ConfigureAwait(false);
            }
            current = -1;
            _status.ConnectionsCompleted();
            _status.SetPhase(SyncPhase.ReconcilingPeople);
            using (new SyncStageTimer(_logger, "people-reconciliation", runs.FirstOrDefault()?.BatchId ?? ""))
            {
                await ReconcilePeopleUnlockedAsync(actor, ct).ConfigureAwait(false);
            }
            _status.SetPhase(SyncPhase.ReconcilingCatalog);
            using (new SyncStageTimer(_logger, "catalog-reconciliation", runs.FirstOrDefault()?.BatchId ?? ""))
            {
                await _catalog.ReconcileAsync(ct).ConfigureAwait(false);
            }
            completed = true;
        }
        catch (Exception exception) when (!ct.IsCancellationRequested)
        {
            // Observe unexpected operation failures without swallowing or reclassifying them.
            if (current >= 0)
            {
                _history.CaptureException(connections[current], runs[current], exception);
            }

            throw;
        }
        finally
        {
            try
            {
                _status.SetPhase(SyncPhase.Finalizing);
                await _history.FinishBatchAsync(runs, completed, ct.IsCancellationRequested, batchElapsed.Elapsed.TotalMilliseconds).ConfigureAwait(false);
            }
            finally
            {
                _status.Completed();
                _logger.LogInformation("Import batch {BatchId} ended after {ElapsedMilliseconds} ms. Reporting reconciled: {ReportingReady}.",
                    runs.FirstOrDefault()?.BatchId, batchElapsed.Elapsed.TotalMilliseconds, completed);
            }
        }
    }

    private async Task ReconcilePeopleUnlockedAsync(string actor, CancellationToken ct)
    {
        var connections = await _store.ReadAllAsync<Connection>(ct).ConfigureAwait(false);
        var users = await _store.ReadAllAsync<ExternalUser>(ct).ConfigureAwait(false);
        var people = (await _store.ReadAllAsync<Person>(ct).ConfigureAwait(false)).ToDictionary(person => person.Id);
        var decisions = await _store.ReadAllAsync<PersonDuplicateDecision>(ct).ConfigureAwait(false);
        var changes = new List<StoredChange>();
        new ImportedPersonMatching(connections, users, people, [], decisions).Reconcile(users, people, decisions, changes, actor);
        if (changes.Count > 0)
        {
            await LibraryAccessReconciliation.AppendAsync(_store, changes, clock?.GetUtcNow() ?? DateTimeOffset.UtcNow,
                TimeSpan.FromHours(_runtime.PermissionFreshnessHours), ct).ConfigureAwait(false);
            await _store.CommitAsync(changes, ct).ConfigureAwait(false);
        }
    }

    private async Task<SyncRun> RefreshConnectionUnlockedAsync(Connection c, SyncRun run, CancellationToken ct, ImportOperationLease? importLease)
    {
        using var connectionElapsed = new SyncStageTimer(_logger, "connection", run.BatchId, c.Id);
        _status.SetPhase(SyncPhase.Reading);
        await _history.StageAsync(run, SyncRunStage.Reading, ct).ConfigureAwait(false);
        var attempt = run.StartedAt!.Value;
        var adapter = Adapter(c);
        ConnectorSnapshot snapshot;
        try
        {
            using var reading = new SyncStageTimer(_logger, "provider-read", run.BatchId, c.Id);
            var since = c.Kind == ProviderKind.Plex ? run.HistorySince : c.LastSuccessfulSync?.AddDays(-2);
            snapshot = importLease is null
                ? await adapter.ReadAsync(c, since, ct).ConfigureAwait(false)
                : await importLease.ReadExternalAsync(() => adapter.ReadAsync(c, since, ct), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ProviderOperations.IsExpectedFailure(ex, ct))
        {
            await _history.FailAsync(c, run, SyncFailure.From(ex, c.Kind), ct, ex).ConfigureAwait(false);
            return run;
        }

        using var preparation = new SyncStageTimer(_logger, "prepare", run.BatchId, c.Id);
        _status.ReportPrepared(c.Id, snapshot.Items.Count, snapshot.Counters.Count);
        _status.SetPhase(SyncPhase.Preparing);
        await _history.StageAsync(run, SyncRunStage.Preparing, ct).ConfigureAwait(false);
        var identityIssue = await IdentityIssueAsync(c, snapshot.Probe, ct).ConfigureAwait(false);
        if (identityIssue is not null)
        {
            await _history.FailAsync(c, run, new SyncFailure("server-identity", identityIssue,
                ["Check this connection's server identity and media-server association in Settings.",
                    "Disable a duplicate connection. Create a new connection if the server changed; keep the original history intact."]), ct).ConfigureAwait(false);
            return run;
        }

        var oldItems = (await _store.ReadAllAsync<SourceItem>(ct).ConfigureAwait(false)).Where(x => x.ConnectionId == c.Id).ToDictionary(x => x.Id);
        var existingUsers = (await _store.ReadAllAsync<ExternalUser>(ct).ConfigureAwait(false)).ToDictionary(x => x.Id);
        foreach (var item in snapshot.Items)
        {
            item.PosterImage = item.Poster is not null ? oldItems.GetValueOrDefault(item.Id)?.PosterImage : null;
        }
        foreach (var user in snapshot.Users)
        {
            var existing = existingUsers.GetValueOrDefault(user.Id);
            user.Avatar ??= existing?.Avatar;
            user.AvatarImage = existing?.AvatarImage;
        }
        (int Downloaded, int Reused, int Failed, string[] Warnings) images = (0, 0, 0, []);
        if (artwork is not null)
        {
            preparation.Pause();
            _status.SetPhase(SyncPhase.Artwork);
            using var artworkElapsed = new SyncStageTimer(_logger, "artwork", run.BatchId, c.Id);
            await _history.StageAsync(run, SyncRunStage.Artwork, ct).ConfigureAwait(false);
            images = importLease is null
                ? await artwork.ImportAsync(c, snapshot.Items, snapshot.Users, ct, (done, total) => _status.ReportImages(c.Id, done, total)).ConfigureAwait(false)
                : await importLease.ReadExternalAsync(() => artwork.ImportAsync(c, snapshot.Items, snapshot.Users, ct, (done, total) => _status.ReportImages(c.Id, done, total)), ct).ConfigureAwait(false);
            preparation.Resume();
            _status.SetPhase(SyncPhase.Preparing);
            await _history.StageAsync(run, SyncRunStage.Preparing, ct).ConfigureAwait(false);
            if (importLease is not null)
            {
                // An account may have been detached or relinked while images were fetched.
                // Build attribution and enrichment from durable state only after reacquiring ownership.
                existingUsers = (await _store.ReadAllAsync<ExternalUser>(ct).ConfigureAwait(false)).ToDictionary(x => x.Id);
            }
        }
        var changes = new List<StoredChange>();
        foreach (var item in snapshot.Items)
        {
            item.FirstObservedAt = oldItems.GetValueOrDefault(item.Id)?.FirstObservedAt ?? attempt;
            item.LastObservedAt = attempt;
            item.Available = true;
            changes.Add(ModelJson.Change(item));
        }
        if (snapshot.CatalogComplete)
        {
            var received = snapshot.Items.Select(x => x.Id).ToHashSet();
            changes.AddRange(oldItems.Values.Where(x => !received.Contains(x.Id)).Select(x => ModelJson.Change(x with { Available = false })));
        }
        snapshot = await PlaybackHistoryValidation.ApplyAsync(_store, c, snapshot, changes, ct).ConfigureAwait(false);
        var people = (await _store.ReadAllAsync<Person>(ct).ConfigureAwait(false)).ToDictionary(person => person.Id);
        var users = snapshot.Users.ToDictionary(x => x.Id);
        var newPeople = new HashSet<string>();
        foreach (var evt in snapshot.Events)
        {
            var id = Identity.For(c.Id, evt.ExternalUserId);
            users.TryAdd(id, new ExternalUser { Id = id, ConnectionId = c.Id, ExternalId = evt.ExternalUserId, Name = "Account " + evt.ExternalUserId, IdentityResolved = false });
        }
        var connections = (await _store.ReadAllAsync<Connection>(ct).ConfigureAwait(false)).ToDictionary(connection => connection.Id);
        SystemIdentityProfiles.Normalize(connections, existingUsers, people, changes);
        SystemIdentityProfiles.Reclassify(connections, existingUsers.Values, people, changes, clock?.GetUtcNow());
        var systemReconciled = changes.Any(change => change.Type is nameof(ExternalUser) or nameof(Person));
        var matching = new ImportedPersonMatching(connections.Values, existingUsers.Values, people, users.Values,
            await _store.ReadAllAsync<PersonDuplicateDecision>(ct).ConfigureAwait(false));
        foreach (var user in users.Values)
        {
            var previous = existingUsers.GetValueOrDefault(user.Id);
            user.IsSystemIdentity = ProviderSystemIdentity.IsKnown(c.Kind, user.ExternalId);
            user.SystemProfileId = previous?.SystemProfileId;
            if (user.IsSystemIdentity)
            {
                if (previous is not null)
                {
                    user.PersonLinkOverridden = previous.PersonLinkOverridden;
                    user.Email ??= previous.Email;
                    user.Avatar ??= previous.Avatar;
                    user.AvatarImage ??= previous.AvatarImage;
                    user.ProviderAccountId ??= previous.ProviderAccountId;
                    user.MediaServerUserId ??= previous.MediaServerUserId;
                    user.JoinedAt ??= previous.JoinedAt;
                    user.IsManaged = previous.IsManaged;
                    if (ImportedPerson.IsPlaceholderName(user.Name, user.ExternalId))
                    {
                        user.Name = previous.Name;
                    }
                }
                user.PersonId = "";
                user.IdentityResolved = false;
                changes.Add(ModelJson.Change(user));
                continue;
            }
            if (string.IsNullOrWhiteSpace(user.Name))
            {
                user.Name = "Account " + user.ExternalId;
                user.IdentityResolved = false;
            }
            var existing = existingUsers.GetValueOrDefault(user.Id);
            var linked = c.MediaServerConnectionId is not null && user.MediaServerUserId is not null
                ? existingUsers.Values.FirstOrDefault(x => x.ConnectionId == c.MediaServerConnectionId && x.ExternalId == user.MediaServerUserId) : null;
            user.Email = string.IsNullOrWhiteSpace(user.Email) ? existing?.Email : user.Email;
            user.PersonLinkOverridden = existing?.PersonLinkOverridden ?? false;
            user.PersonId = existing?.PersonId ?? linked?.PersonId ?? matching.Match(user) ?? Identity.For("person", user.Id);
            // A history stub must not replace names or membership information from a prior import.
            if (!user.IdentityResolved && existing is not null && !string.IsNullOrWhiteSpace(existing.Name))
            {
                user.Name = existing.Name.Trim();
                user.IdentityResolved = existing.IdentityResolved && user.Name != "Account " + user.ExternalId && user.Name != "Plex account " + user.ExternalId;
                user.IsManaged = existing.IsManaged;
            }
            user.Email ??= existing?.Email;
            user.Avatar ??= existing?.Avatar;
            user.AvatarImage ??= existing?.AvatarImage;
            user.ProviderAccountId ??= existing?.ProviderAccountId;
            var personId = Identity.PersonId(user.PersonId, people);
            user.PersonId = personId;
            if (people.TryGetValue(personId, out var person))
            {
                var enriched = ImportedPerson.Enrich(person, existing, user);
                people[personId] = enriched;
                changes.Add(ModelJson.Change(enriched));
            }
            else
            {
                var created = new Person { Id = personId, Name = user.Name, Email = user.Email, LibraryAccess = new() };
                people[personId] = created;
                changes.Add(ModelJson.Change(created));
                newPeople.Add(personId);
            }
            changes.Add(ModelJson.Change(user));
        }
        var currentAccounts = new Dictionary<string, ExternalUser>(existingUsers);
        foreach (var user in users.Values)
        {
            currentAccounts[user.Id] = user;
        }
        var permissionTime = clock?.GetUtcNow() ?? attempt;
        if (c.Kind is ProviderKind.Plex or ProviderKind.Jellyfin && snapshot.Probe is not null)
        {
            changes.Add(ModelJson.Change(new LibraryCatalog
            {
                Id = c.Id,
                ServerIdentity = snapshot.Probe.ServerIdentity,
                Libraries = snapshot.Probe.Libraries
            }));
            var oldPermissions = (await _store.ReadAllAsync<AccountLibraryAccess>(ct).ConfigureAwait(false))
                .Where(access => access.ConnectionId == c.Id).ToDictionary(access => access.Id);
            foreach (var observation in snapshot.LibraryAccess)
            {
                if (ProviderSystemIdentity.IsKnown(c.Kind, observation.ExternalId))
                {
                    continue;
                }
                oldPermissions.Remove(observation.Id, out var previous);
                observation.ObservedAt = permissionTime;
                if (observation.Status is LibraryAccessStatus.Verified or LibraryAccessStatus.Denied || observation.Reason == LibraryAccessReason.ContentRestricted)
                {
                    observation.VerifiedAt = permissionTime;
                    observation.LastVerifiedStatus = observation.Status;
                    observation.LastVerifiedReason = observation.Reason;
                }
                else if (previous is not null)
                {
                    // Transient uncertainty cannot create grants or reset the last known privacy decision.
                    observation.LibraryIds = previous.LibraryIds;
                    observation.VerifiedAt = previous.VerifiedAt;
                    observation.LastVerifiedStatus = previous.LastVerifiedStatus ?? previous.Status;
                    observation.LastVerifiedReason = previous.LastVerifiedReason ?? previous.Reason;
                }
                changes.Add(ModelJson.Change(observation));
            }
            if (snapshot.LibraryAccessComplete)
            {
                foreach (var removed in oldPermissions.Values)
                {
                    changes.Add(ModelJson.Change(removed with
                    {
                        Status = LibraryAccessStatus.Denied,
                        Reason = LibraryAccessReason.AccountDisabled,
                        LibraryIds = [],
                        ObservedAt = permissionTime,
                        VerifiedAt = permissionTime,
                        LastVerifiedStatus = LibraryAccessStatus.Denied,
                        LastVerifiedReason = LibraryAccessReason.AccountDisabled
                    }));
                }
            }
            else
            {
                foreach (var unavailable in oldPermissions.Values)
                {
                    changes.Add(ModelJson.Change(unavailable with
                    {
                        Status = LibraryAccessStatus.Unknown,
                        Reason = LibraryAccessReason.Unavailable,
                        Diagnostic = new("permissionRefresh", LibraryAccessDiagnosticCode.ProviderUnavailable, []),
                        ObservedAt = permissionTime,
                        LastVerifiedStatus = unavailable.LastVerifiedStatus ?? unavailable.Status,
                        LastVerifiedReason = unavailable.LastVerifiedReason ?? unavailable.Reason
                    }));
                }
            }
        }
        var beforeClassification = changes.Count;
        SystemIdentityProfiles.Reclassify(connections, currentAccounts.Values, people, changes, clock?.GetUtcNow());
        if (systemReconciled || changes.Count != beforeClassification)
        {
            changes.Add(ModelJson.Change(new AuditEntry
            {
                At = clock?.GetUtcNow() ?? attempt,
                Actor = run.RequestedBy,
                Action = "system.identity.reconciled",
                Detail = $"Connection {c.Id}: known provider placeholders retained without personal attribution."
            }));
        }
        changes.AddRange(snapshot.Events.Select(ModelJson.Change));
        changes.AddRange(snapshot.Counters.Select(ModelJson.Change));
        foreach (var request in snapshot.Requests)
        {
            if (c.Kind == ProviderKind.Seerr && (string.IsNullOrWhiteSpace(request.ExternalUserId) || string.IsNullOrWhiteSpace(request.RequesterName)))
            {
                var previous = await _store.ReadAsync<MediaRequest>(request.Id, ct).ConfigureAwait(false);
                if (previous is not null && previous.ConnectionId == c.Id && request.ConnectionId == c.Id &&
                    previous.ExternalId == request.ExternalId && SameRequestMedia(previous, request) &&
                    (string.IsNullOrWhiteSpace(request.ExternalUserId) || request.ExternalUserId == previous.ExternalUserId))
                {
                    // An omitted/deleted account cannot erase the requester observed on this exact request.
                    // A different supplied account or media identity must never inherit that attribution.
                    request.ExternalUserId = string.IsNullOrWhiteSpace(request.ExternalUserId) ? previous.ExternalUserId : request.ExternalUserId;
                    request.RequesterName = string.IsNullOrWhiteSpace(request.RequesterName) ? previous.RequesterName : request.RequesterName;
                }
            }
            changes.Add(ModelJson.Change(request));
        }
        if (snapshot.WatchTime is not null)
        {
            changes.Add(ModelJson.Change(snapshot.WatchTime));
        }
        // Retain historical counters for removed users; erasing their last-played
        // evidence would make media look unused. Current rows are upserted above.
        var from = snapshot.DetailedHistoryFrom;
        c.DetailedHistoryFrom = from.HasValue ? c.DetailedHistoryFrom.HasValue ?
            (c.DetailedHistoryFrom < from ? c.DetailedHistoryFrom : from) : from : null;
        c.PlaybackHistoryVersion = snapshot.PlaybackHistoryVersion ?? c.PlaybackHistoryVersion;
        c.ActivityHistoryVersion = snapshot.ActivityHistoryVersion ?? c.ActivityHistoryVersion;
        c.ServerIdentity = snapshot.Probe?.ServerIdentity ?? c.ServerIdentity;
        c.Version = snapshot.Probe?.Version ?? c.Version;
        c.LastAttempt = attempt;
        c.LastSuccessfulSync = DateTimeOffset.UtcNow;
        c.Error = null;
        c.Warnings = [.. snapshot.Warnings, .. images.Warnings];
        changes.Add(ModelJson.Change(c));
        var receivedIds = snapshot.Items.Select(item => item.Id).ToHashSet();
        var uniqueItems = snapshot.Items.DistinctBy(item => item.Id).ToArray();
        var completed = run with
        {
            Status = SyncRunStatus.Running,
            Stage = SyncRunStage.Saving,
            SourceCommitted = true,
            Counts = new SyncImportCounts
            {
                Movies = uniqueItems.Count(item => item.Kind == MediaKind.Movie),
                Series = uniqueItems.Count(item => item.Kind == MediaKind.Series),
                Episodes = uniqueItems.Count(item => item.Kind == MediaKind.Episode),
                NewItems = uniqueItems.Count(item => !oldItems.ContainsKey(item.Id)),
                UnavailableItems = snapshot.CatalogComplete ? oldItems.Values.Count(item => item.Available && !receivedIds.Contains(item.Id)) : 0,
                People = users.Values.Where(user => !user.IsSystemIdentity).Select(user => user.PersonId).Distinct().Count(),
                NewPeople = newPeople.Count,
                PlaybackRecords = snapshot.Events.DistinctBy(evt => evt.Id).Count(),
                UsageCounters = snapshot.Counters.DistinctBy(counter => counter.Id).Count(),
                WatchTimeBuckets = snapshot.WatchTime?.BucketCount ?? 0,
                ImagesDownloaded = images.Downloaded,
                ImagesReused = images.Reused,
                ImageFailures = images.Failed,
                Requests = snapshot.Requests.DistinctBy(request => request.Id).Count()
            },
            Titles =
            [
                .. uniqueItems.Where(item => item.Kind is MediaKind.Movie or MediaKind.Series).OrderBy(item => item.Title, StringComparer.OrdinalIgnoreCase)
                    .Take(100).Select(item => new SyncedTitle(item.Id, item.Title[..Math.Min(200, item.Title.Length)], item.Kind, !oldItems.ContainsKey(item.Id)))
            ],
            People =
            [
                .. users.Values.Where(user => !user.IsSystemIdentity).DistinctBy(user => user.PersonId).OrderBy(user => user.Name, StringComparer.OrdinalIgnoreCase).Take(100)
                    .Select(user => new SyncedPerson(user.PersonId!, user.Name[..Math.Min(200, user.Name.Length)], newPeople.Contains(user.PersonId!)))
            ],
            Warnings = [.. c.Warnings.Take(20).Select(warning => warning[..Math.Min(500, warning.Length)])]
        };
        preparation.Dispose();
        using var saving = new SyncStageTimer(_logger, "snapshot-save", run.BatchId, c.Id);
        _status.SetPhase(SyncPhase.Saving);
        await _history.StageAsync(run, SyncRunStage.Saving, ct).ConfigureAwait(false);
        changes.Add(ModelJson.Change(completed));
        await LibraryAccessReconciliation.AppendAsync(_store, changes, clock?.GetUtcNow() ?? attempt, TimeSpan.FromHours(_runtime.PermissionFreshnessHours), ct).ConfigureAwait(false);
        await _store.CommitWithProgressAsync(changes, new SyncWriteProgress(_status, c.Id), ct).ConfigureAwait(false);
        saving.Dispose();
        // This marker and the counts describe the already durable transaction, even if
        // recording the terminal diagnostic or final batch reconciliation later fails.
        run.SourceCommitted = true;
        run.Counts = completed.Counts;
        run.Titles = completed.Titles;
        run.People = completed.People;
        run.Warnings = completed.Warnings;
        return await _history.SucceedAsync(run, connectionElapsed.ElapsedMilliseconds, ct).ConfigureAwait(false);
    }

    private static bool SameRequestMedia(MediaRequest previous, MediaRequest current) => previous.Kind == current.Kind &&
        (string.IsNullOrWhiteSpace(previous.TmdbId) || string.IsNullOrWhiteSpace(current.TmdbId) || previous.TmdbId == current.TmdbId) &&
        (string.IsNullOrWhiteSpace(previous.TvdbId) || string.IsNullOrWhiteSpace(current.TvdbId) || previous.TvdbId == current.TvdbId) &&
        (!string.IsNullOrWhiteSpace(previous.TmdbId) && previous.TmdbId == current.TmdbId ||
            !string.IsNullOrWhiteSpace(previous.TvdbId) && previous.TvdbId == current.TvdbId);

    private async Task<string?> IdentityIssueAsync(Connection c, ProbeResult? probe, CancellationToken ct)
    {
        if (probe is null)
        {
            return null;
        }
        if (c.Kind is ProviderKind.Plex or ProviderKind.Jellyfin or ProviderKind.Tautulli &&
            c.ServerIdentity is not null && c.ServerIdentity != probe.ServerIdentity)
        {
            return "This connection now identifies a different server. Disable it and create a new connection to preserve provenance.";
        }
        var connections = await _store.ReadAllAsync<Connection>(ct).ConfigureAwait(false);
        if (c.Kind is ProviderKind.Plex or ProviderKind.Jellyfin && connections.Any(x => x.Id != c.Id && x.Enabled &&
            x.Kind == c.Kind && x.ServerIdentity == probe.ServerIdentity))
        {
            return "This media server is already connected. Duplicate server imports are disabled.";
        }
        if (c.Kind == ProviderKind.Tautulli)
        {
            var plex = connections.FirstOrDefault(x => x.Id == c.MediaServerConnectionId && x.Kind == ProviderKind.Plex && x.Enabled);
            if (plex?.ServerIdentity != probe.ServerIdentity)
            {
                return "Tautulli's server identity does not match the associated Plex connection.";
            }
        }
        return null;
    }

    /// <summary>Samples live sessions without counting pauses, seeks, outages or long observation gaps.</summary>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>A task that completes when the operation finishes.</returns>
    public async Task SampleAsync(CancellationToken ct)
    {
        if (_runtime.DemoMode || Running)
        {
            return;
        }
        using var lease = await _gate.EnterAsync(ct).ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        foreach (var c in (await _store.ReadAllAsync<Connection>(ct).ConfigureAwait(false)).Where(x => x.Enabled && x.Kind is ProviderKind.Plex or ProviderKind.Jellyfin))
        {
            PlaybackObservation[] observations;
            try
            {
                observations = await Adapter(c).ObserveAsync(c, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ProviderOperations.IsExpectedFailure(ex, ct))
            {
                _logger.LogWarning(_diagnostics.Sanitize(ex, c), "Live playback sampling failed for connection {ConnectionId}; active sessions are preserved.", c.Id);
                // An unavailable server must not finalize all of its active sessions.
                continue;
            }
            var samples = (await _store.ReadAllAsync<SessionSample>(ct).ConfigureAwait(false)).Where(x => x.ConnectionId == c.Id).ToDictionary(x => x.Id);
            var changes = new List<StoredChange>();
            var accounts = (await _store.ReadAllAsync<ExternalUser>(ct).ConfigureAwait(false)).Where(x => x.ConnectionId == c.Id).ToArray();
            var knownUsers = accounts.Select(x => x.ExternalId).ToHashSet();
            var verifiedIds = accounts.Where(x => x.ProviderAccountId is not null).GroupBy(x => x.ProviderAccountId!)
                .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.Single().ExternalId);
            var current = new HashSet<string>();
            foreach (var observation in observations)
            {
                var observed = observation with
                {
                    ExternalUserId = verifiedIds.GetValueOrDefault(observation.ExternalUserId) ?? observation.ExternalUserId
                };
                if (knownUsers.Add(observed.ExternalUserId))
                {
                    var userId = Identity.For(c.Id, observed.ExternalUserId);
                    var personId = Identity.For("person", userId);
                    changes.Add(ModelJson.Change(new ExternalUser
                    {
                        Id = userId,
                        ConnectionId = c.Id,
                        ExternalId = observed.ExternalUserId,
                        PersonId = personId,
                        Name = "Account " + observed.ExternalUserId,
                        IdentityResolved = false
                    }));
                    changes.Add(ModelJson.Change(new Person { Id = personId, Name = "Account " + observed.ExternalUserId, LibraryAccess = new() }));
                }
                var sampleId = Identity.For(c.Id, observed.SessionId, observed.ExternalItemId, observed.ExternalUserId);
                current.Add(sampleId);
                var old = samples.GetValueOrDefault(sampleId);
                var sample = old ?? new SessionSample
                {
                    Id = sampleId,
                    ConnectionId = c.Id,
                    SessionId = observed.SessionId,
                    ExternalItemId = observed.ExternalItemId,
                    ExternalUserId = observed.ExternalUserId,
                    StartedAt = now
                };
                sample.ActiveSeconds += ActiveDelta(old, observed, now);
                sample.PositionSeconds = Math.Max(0, observed.PositionSeconds);
                sample.LastSampleAt = now;
                sample.Paused = observed.Paused;
                sample.ProgressPercent = observed.ProgressPercent;
                changes.Add(ModelJson.Change(sample));
                changes.Add(ModelJson.Change(ObservedEvent(sample, false)));
            }
            foreach (var previous in samples.Values.Where(x => !current.Contains(x.Id)))
            {
                changes.Add(ModelJson.Change(ObservedEvent(previous, true)));
                changes.Add(new StoredChange(nameof(SessionSample), previous.Id, null));
            }
            await _store.CommitAsync(changes, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Computes the conservative active duration since the previous successful observation.</summary>
    /// <param name="previous">The previous successful live observation, or null for a new session.</param>
    /// <param name="observation">The current playback position and pause state.</param>
    /// <param name="now">The current evaluation or observation timestamp.</param>
    /// <returns>Active seconds bounded by elapsed time, or zero for ambiguous movement or gaps.</returns>
    public static double ActiveDelta(SessionSample? previous, PlaybackObservation observation, DateTimeOffset now)
    {
        if (previous is null || previous.Paused || observation.Paused)
        {
            return 0;
        }
        var elapsed = (now - previous.LastSampleAt).TotalSeconds;
        var progress = observation.PositionSeconds - previous.PositionSeconds;
        return elapsed is > 0 and <= 90 && progress is > 0 && progress <= elapsed * 2.5 + 5 ? Math.Min(elapsed, progress) : 0;
    }

    private static PlayEvent ObservedEvent(SessionSample s, bool finalized) => new()
    {
        Id = Identity.For("observation", s.Id, s.StartedAt.ToString("O")),
        ConnectionId = s.ConnectionId,
        MediaServerConnectionId = s.ConnectionId,
        ExternalItemId = s.ExternalItemId,
        ExternalUserId = s.ExternalUserId,
        ExternalEventId = s.Id + ":" + s.StartedAt.ToString("O"),
        StartedAt = s.StartedAt,
        EndedAt = s.LastSampleAt,
        ActiveSeconds = s.ActiveSeconds,
        ProgressPercent = s.ProgressPercent,
        Evidence = EvidenceKind.ObservedSession,
        Finalized = finalized
    };
}
