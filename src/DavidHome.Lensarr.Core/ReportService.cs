using System.Text;
using System.Text.Json;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;
using Microsoft.Extensions.Logging;

namespace DavidHome.Lensarr.Core;

/// <summary>Builds entitled recipient reports and manages persistent notice delivery without unsafe retries.</summary>
/// <param name="store">Transactional application document persistence.</param>
/// <param name="catalog">Logical catalog reconciliation and snapshot access.</param>
/// <param name="gate">The shared gate that serializes operations affecting cleanup decisions.</param>
/// <param name="sender">The notice sender that reports SMTP acceptance or failure.</param>
/// <param name="cleanup">Reviewed cleanup state, captured notice rules and audit operations.</param>
/// <param name="renderer">The host's HTML notice renderer, shared by exports and queued email.</param>
/// <param name="runtime">Validated public URL override used consistently by exported and queued reports.</param>
/// <param name="logger">Reports handled operation failures with their original diagnostic evidence.</param>
/// <param name="diagnostics">Removes saved credentials before logging.</param>
/// <param name="workflow">Starts the wait after the exact notice obligations are complete.</param>
/// <param name="coordinator">Arbitrates cancellation and SMTP claims.</param>
/// <param name="clock">The controllable notice clock.</param>
/// <param name="queries">Bounded current inventory identity checks.</param>
/// <param name="notices">Private full-list capabilities and protected mail content.</param>
/// <param name="outbox">Bounded due reads and atomic SMTP claims.</param>
/// <param name="smtpSession">Supervised, bounded SMTP transport and durable lease renewal.</param>
public sealed class ReportService(IReportingStore store, CatalogService catalog, OperationGate gate,
    IReportSender sender, CleanupService cleanup, IReportRenderer renderer, ReportingRuntime runtime, ILogger<ReportService> logger, IExceptionDiagnostics diagnostics, CleanupWorkflowService workflow, CleanupCoordinator coordinator, TimeProvider clock, IReportingQueries queries, PublicNoticeService notices, INoticeOutbox outbox, SmtpDispatchSession smtpSession)
{
    private readonly ILogger<ReportService> _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    private readonly IExceptionDiagnostics _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
    private readonly IReportingStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly CatalogService _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
    private readonly OperationGate _gate = gate ?? throw new ArgumentNullException(nameof(gate));
    private readonly IReportSender _sender = sender ?? throw new ArgumentNullException(nameof(sender));
    private readonly CleanupService _cleanup = cleanup ?? throw new ArgumentNullException(nameof(cleanup));
    private readonly IReportRenderer _renderer = renderer ?? throw new ArgumentNullException(nameof(renderer));
    private readonly ReportingRuntime _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
    private readonly IReportingQueries _queries = queries ?? throw new ArgumentNullException(nameof(queries));
    private readonly PublicNoticeService _notices = notices ?? throw new ArgumentNullException(nameof(notices));
    private readonly NoticeRecipientReviewService _recipientReviews = new(store, cleanup, gate, coordinator, clock, queries);

    /// <summary>Reviews the exact captured recipients without changing the plan or sending mail.</summary>
    /// <param name="id">The unchanged notice-stage plan.</param>
    /// <param name="ct">Caller cancellation.</param>
    /// <returns>Current facts and a concurrency proof for explicit confirmation.</returns>
    public Task<NoticeRecipientReview> ReviewRecipientsAsync(string id, CancellationToken ct) =>
        _recipientReviews.ReviewRecipientsAsync(id, ct);

    /// <summary>Explicitly prepares a new notice revision before any historical delivery or capability exists.</summary>
    /// <param name="id">The unchanged plan.</param>
    /// <param name="revision">The displayed revision.</param>
    /// <param name="fingerprint">The displayed current-facts proof.</param>
    /// <param name="actor">The authenticated administrator.</param>
    /// <param name="ct">Caller cancellation.</param>
    /// <returns>The unchanged plan selection with its new notice capture.</returns>
    public Task<CleanupBatch> PrepareRecipientRevisionAsync(string id, int revision, string fingerprint, string actor, CancellationToken ct) =>
        _recipientReviews.PrepareRecipientRevisionAsync(id, revision, fingerprint, actor, ct);

    /// <summary>Separates an entitled recipient&apos;s requested and other planned titles using typed Seerr identities.</summary>
    /// <param name="batch">The active or previewed cleanup plan.</param>
    /// <param name="person">The reviewed canonical recipient and confirmed library entitlements.</param>
    /// <param name="snapshot">The coherent imported catalog and evidence snapshot.</param>
    /// <param name="now">Optional authoritative read-time freshness clock.</param>
    /// <param name="unverifiedIdentities">Shared failed identity checks for this snapshot, or null to verify locally.</param>
    /// <param name="sharedImpacts">Shared notice-only physical-impact proofs, or null to calculate for this bounded snapshot.</param>
    /// <returns>Exactly two title sections with request context and missing-evidence warnings.</returns>
    public static RecipientReport Build(CleanupBatch batch, Person person, LibrarySnapshot snapshot, IReadOnlySet<string>? unverifiedIdentities = null, DateTimeOffset? now = null,
        IReadOnlyDictionary<string, string[]>? sharedImpacts = null)
    {
        unverifiedIdentities ??= UnverifiedIdentities(batch, snapshot);
        sharedImpacts ??= SharedImpacts(batch, snapshot);
        var userMap = AnalyticsService.UserPersonMap(snapshot);
        var enabledSeerr = snapshot.Connections.Where(x => x.Enabled && x.Kind == ProviderKind.Seerr).Select(x => x.Id).ToHashSet();
        var requests = snapshot.Requests.Where(x => enabledSeerr.Contains(x.ConnectionId) &&
            userMap.GetValueOrDefault(Identity.For(x.ConnectionId, x.ExternalUserId)) == person.Id).ToArray();
        var requestMatchingKnown = enabledSeerr.Count > 0 && snapshot.Users.Any(user => enabledSeerr.Contains(user.ConnectionId) &&
            userMap.GetValueOrDefault(Identity.For(user.ConnectionId, user.ExternalId)) == person.Id);
        var requested = new List<ReportItem>();
        var other = new List<ReportItem>();
        var warnings = new List<string>();
        if (enabledSeerr.Count == 0)
        {
            warnings.Add("No enabled Seerr connection; explicit requests could not be matched.");
        }
        var unavailable = 0;
        var inaccessible = 0;
        var changed = 0;
        foreach (var target in batch.Targets.Where(x => x.Status == TargetStatus.Pending))
        {
            var titleKey = target.ParentTitleKey ?? CleanupScopes.ParentKey(target.ItemKey);
            var item = snapshot.Titles.SingleOrDefault(x => x.Key == titleKey || x.Aliases.Contains(titleKey));
            if (item is null)
            {
                unavailable++;
                continue;
            }
            var libraries = target.LibraryIds.Length > 0 ? target.LibraryIds.Intersect(item.LibraryIds) : item.LibraryIds;
            if (target.SourceItemIds.Length > 0)
            {
                var selectedSources = snapshot.Sources.Where(source => target.SourceItemIds.Contains(source.Id) && source.Available &&
                    snapshot.Connections.Any(connection => connection.Enabled && connection.Id == source.ConnectionId) &&
                    item.Sources.Any(root => root.Id == source.Id || source.Kind == MediaKind.Episode &&
                        root.ConnectionId == source.ConnectionId && root.ExternalId == source.SeriesExternalId && root.LibraryId == source.LibraryId));
                libraries = libraries.Intersect(selectedSources.Select(source => source.ConnectionId + ":" + source.LibraryId));
            }
            var authorizedLibraries = libraries.Concat(sharedImpacts.GetValueOrDefault(target.ItemKey) ?? [])
                .Where(library => LibraryAccessRules.Allows(person, library, now ?? DateTimeOffset.UtcNow)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            if (authorizedLibraries.Length == 0)
            {
                inaccessible++;
                continue;
            }
            if (unverifiedIdentities.Contains(target.ItemKey))
            {
                changed++;
                continue;
            }
            var related = requests.Where(x => x.Kind == item.Kind && item.Sources.Any(s =>
                x.TmdbId is not null && s.ProviderIds.GetValueOrDefault("tmdb") == x.TmdbId ||
                x.TvdbId is not null && s.ProviderIds.GetValueOrDefault("tvdb") == x.TvdbId)).ToArray();
            var matches = target.ScopeKind == CleanupScopeKind.WholeTitle ? related : related.Where(request =>
                target.SeasonNumber is { } season && request.Seasons.Contains(season)).ToArray();
            var context = related.Length == 0 ? null : string.Join("; ", related.Select(x =>
                (x.Is4K ? "4K request" : "Request") + (x.Seasons.Length > 0 ? " · seasons " + string.Join(", ", x.Seasons.Order()) :
                    item.Kind == MediaKind.Series ? " · season scope not recorded" : "")));
            if (context is not null && target.ScopeKind != CleanupScopeKind.WholeTitle)
            {
                context += " · related series/season request; no episode-specific request is inferred";
            }
            RequestRelationship relationship;
            if (matches.Length > 0)
            {
                relationship = item.Kind == MediaKind.Movie ? RequestRelationship.DirectMovie
                    : matches.Any(request => request.Seasons.Length > 0) ? RequestRelationship.RelatedSeason : RequestRelationship.RelatedSeries;
            }
            else if (!requestMatchingKnown || item.Kind == MediaKind.Series && related.Length > 0 &&
                (related.Any(request => request.Seasons.Length == 0) || target.ScopeKind != CleanupScopeKind.WholeTitle && target.SeasonNumber is null))
            {
                relationship = RequestRelationship.Unknown;
            }
            else
            {
                relationship = RequestRelationship.NoMatchingRequest;
            }
            var report = new ReportItem(target.ItemKey, target.Title, target.Reason, target.EstimatedBytes, context)
            {
                AuthorizedLibraryIds = authorizedLibraries,
                EpisodeLabels = target.EpisodeLabels,
                ScopeKind = target.ScopeKind,
                Relationship = relationship
            };
            (matches.Length > 0 ? requested : other).Add(report);
        }
        if (changed > 0)
        {
            warnings.Add("Some planned identities could not be verified against current inventory. An administrator should refresh and review the plan before sending.");
        }
        if (unavailable > 0)
        {
            warnings.Add("Some planned items are no longer available in the current catalog. Resync and review the plan before sending.");
        }
        if (inaccessible > 0 && person.LibraryAccessConfirmed)
        {
            warnings.Add("Some planned items are outside this person's confirmed access or their selected library copies are no longer available. Review library access and the plan before sending.");
        }
        if (!person.LibraryAccessConfirmed)
        {
            warnings.Add("Review this person's library access: synced permissions are unavailable or no libraries are selected.");
        }
        if (enabledSeerr.Count > 0 && !requestMatchingKnown)
        {
            warnings.Add("No linked Seerr account. Review account matching before sending this report.");
        }
        return new RecipientReport(batch.Id, person.Id, person.Name, person.Email, batch.DeleteAfter,
            [.. requested], [.. other], [.. warnings])
        { NoticeDays = batch.NoticeDays, BatchName = batch.Name, BatchRevision = batch.Revision, IdentityVerificationFailed = unverifiedIdentities.Count > 0 };
    }

    /// <summary>Builds current entitled recipient previews without sending or queuing notices.</summary>
    /// <param name="id">The stable identifier of the document or cleanup plan.</param>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>Personalized report previews for the plan&apos;s configured recipients.</returns>
    public async Task<RecipientReport[]> PreviewAsync(string id, CancellationToken ct)
    {
        var batch = await _cleanup.RequiredAsync(id, ct).ConfigureAwait(false);
        var snapshot = await _catalog.ReadAsync(ct).ConfigureAwait(false);
        return BuildPreviews(batch, snapshot);
    }

    private RecipientReport[] BuildPreviews(CleanupBatch batch, LibrarySnapshot snapshot)
    {
        var unverified = UnverifiedIdentities(batch, snapshot);
        var impacts = SharedImpacts(batch, snapshot);
        return [.. SystemIdentityProfiles.Classify(snapshot.Connections, snapshot.Users, snapshot.People).Values
            .Where(person => !person.IsSystemIdentity && person.MergedIntoId is null && person.ReportEnabled)
            .Select(person => Build(batch, person, snapshot, unverified, clock.GetUtcNow(), impacts))];
    }

    /// <summary>Calculates bounded frozen physical-impact proofs once for all recipients in a report page or batch.</summary>
    /// <param name="batch">The exact frozen pending selections.</param>
    /// <param name="snapshot">Current source and canonical inventory for those selections.</param>
    /// <returns>Only independently proven alternative library scopes, without changing deletion selections.</returns>
    public static IReadOnlyDictionary<string, string[]> SharedImpacts(CleanupBatch batch, LibrarySnapshot snapshot)
    {
        var result = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var target in batch.Targets.Where(target => target.Status == TargetStatus.Pending))
        {
            var key = target.ParentTitleKey ?? CleanupScopes.ParentKey(target.ItemKey);
            var title = snapshot.Titles.SingleOrDefault(title => title.Key == key || title.Aliases.Contains(key));
            if (title is not null)
            {
                result[target.ItemKey] = NoticeAssetImpact.Libraries(target, title, snapshot);
            }
        }
        return result;
    }

    /// <summary>Queues one stable delivery per captured notice-plan revision and captured recipient.</summary>
    /// <param name="id">The stable identifier of the document or cleanup plan.</param>
    /// <param name="actor">The authenticated administrator name or background operation actor.</param>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <param name="requestBase">The effective HTTP request base, captured at the queue boundary when available.</param>
    /// <returns>A task that completes when the operation finishes.</returns>
    public async Task<NoticeQueueResult> QueueAsync(string id, string actor, CancellationToken ct, string? requestBase = null)
    {
        NoticeQueueCapture capture;
        using (await _gate.EnterAccountChangeAsync(ct).ConfigureAwait(false))
        {
            capture = await _queries.CaptureNoticeQueueAsync(id, ct).ConfigureAwait(false);
        }
        var batch = capture.Batch;
        if (batch.Status != BatchStatus.Notices || batch.NoticesStartedAt is null)
        {
            throw NoticePreparationErrors.Create("Prepare this plan’s notices before sending them. This does not authorize deletion.",
                new(NoticePreparationKind.PreparationConflict, NoticePreparationReason.PlanChanged, null, NoticePreparationAction.RefreshPlan));
        }
        if (batch.NoticeRecipientIds.Length == 0 || batch.NoticeRecipientIds.Distinct(StringComparer.Ordinal).Count() != batch.NoticeRecipientIds.Length)
        {
            throw NoticePreparationErrors.Create("The captured recipient list is empty or ambiguous. Review the notice plan before sending.",
                new(NoticePreparationKind.PreparationConflict, NoticePreparationReason.PlanChanged, null, NoticePreparationAction.OpenCleanup));
        }
        var settings = capture.Settings;
        var snapshot = new LibrarySnapshot(capture.Connections, capture.Sources, capture.Titles, capture.Accounts, capture.People, [], [], capture.Requests, [], []);
        var reports = BuildPreviews(batch, snapshot);
        var recipientEvidence = NoticeRecipientSafety.Classify(snapshot.Connections, snapshot.Users, snapshot.People);
        var people = recipientEvidence.People;
        var impacts = SharedImpacts(batch, snapshot);
        var requirements = batch.Targets.Select(target => target.LibraryIds.Concat(impacts.GetValueOrDefault(target.ItemKey) ?? []).Distinct(StringComparer.Ordinal).ToArray()).ToArray();
        var acknowledgementByPerson = capture.Acknowledgements.ToDictionary(approval => approval.PersonId, StringComparer.Ordinal);
        var revokedAcknowledgements = capture.RevokedAcknowledgementIds.ToHashSet(StringComparer.Ordinal);
        var scopeHash = NoticeRecipientAcknowledgementBinding.Scope(batch, requirements);
        var selectionHash = NoticeRecipientAcknowledgementBinding.Scope(batch, []);
        var expectedDeliveries = capture.Deliveries;
        var previousByPerson = expectedDeliveries.ToLookup(delivery => delivery.PersonId);
        var ledger = batch.NoticeExclusions.ToList();
        var changes = new List<StoredChange>();
        var pendingExclusions = new Dictionary<string, ReportDelivery>(StringComparer.Ordinal);
        var queued = new List<ReportDelivery>();
        var excludedSystem = 0;
        var excludedMissingEmail = 0;
        var excludedCurrentFacts = 0;
        var alreadyPrepared = 0;
        foreach (var recipient in batch.NoticeRecipientIds.Distinct(StringComparer.Ordinal))
        {
            var deliveryId = Identity.For(batch.Id, batch.Revision.ToString(), recipient);
            var previous = previousByPerson[recipient].ToArray();
            people.TryGetValue(recipient, out var currentPerson);
            var disposition = NoticeRecipientDisposition.Classify(batch, recipient, currentPerson,
                recipientEvidence.ProvenSystemPeople.Contains(recipient), false, previous.SingleOrDefault(), requirements, clock.GetUtcNow(),
                acknowledgementByPerson.GetValueOrDefault(recipient),
                revokedAcknowledgements.Contains(NoticeRecipientAcknowledgementBinding.Id(batch, recipient)), scopeHash, selectionHash, allowCurrentCaptureCandidate: true);
            if (previous.Length == 1 && previous[0].Status == DeliveryStatus.Excluded && ledger.Any(entry => entry.PersonId == recipient))
            {
                alreadyPrepared++;
                continue;
            }
            if (disposition.Disposition is "heldReview" or "heldBlocked" && CanAutomaticallyNotNotify(disposition, previous))
            {
                excludedCurrentFacts++;
                var at = clock.GetUtcNow();
                var excluded = new ReportDelivery
                {
                    Id = deliveryId,
                    BatchId = batch.Id,
                    BatchRevision = batch.Revision,
                    PersonId = recipient,
                    RecipientName = disposition.Name,
                    CreatedAt = previous.SingleOrDefault()?.CreatedAt ?? at,
                    Status = DeliveryStatus.Excluded,
                    SmtpAttemptCount = 0,
                    ExclusionReason = NoticeExclusionReason.CurrentFactsUnavailable,
                    ExcludedAt = at,
                    Error = "Not notified before SMTP: current recipient safety checks did not permit this message."
                };
                ledger.Add(new(recipient, NoticeExclusionReason.CurrentFactsUnavailable, batch.Revision, deliveryId, at)
                {
                    FrozenSelectionHash = selectionHash,
                    ReasonCode = disposition.Reason
                });
                pendingExclusions.Add(deliveryId, excluded);
                changes.Add(ModelJson.Change(excluded));
                changes.Add(ModelJson.Change(new AuditEntry
                {
                    Id = Guid.NewGuid().ToString("N"),
                    At = at,
                    Actor = actor,
                    Action = "notice.recipient.not-notified",
                    Detail = JsonSerializer.Serialize(new
                    {
                        BatchId = batch.Id,
                        batch.Revision,
                        PersonId = recipient,
                        ReasonCode = disposition.Reason,
                        DeliveryId = deliveryId,
                        SmtpAttempts = 0,
                        HasMessage = false,
                        HasCapability = false
                    }, ModelJson.Options)
                }));
                continue;
            }
            if (previous.Length == 1 && previous[0].Status == DeliveryStatus.ReviewRequired && disposition.Disposition != "eligible")
            {
                var heldStatus = disposition.Reason == "eligible"
                    ? disposition with { RequiresReview = true, Reason = previous[0].PreparationReason ?? "accessChanged" }
                    : disposition;
                changes.Add(ModelJson.Change(NoticePreparationHolds.Create(batch, recipient, heldStatus, clock.GetUtcNow(), previous[0])));
                continue;
            }
            if (previous.Length == 0 && disposition.Disposition is "heldReview" or "heldBlocked")
            {
                changes.Add(ModelJson.Change(NoticePreparationHolds.Create(batch, recipient, disposition, clock.GetUtcNow())));
                continue;
            }
            var reason = NoticeRecipientSafety.ExclusionReason(recipient, recipientEvidence);
            if (previous.Length > 0 && previous[0].Status != DeliveryStatus.ReviewRequired &&
                reason != NoticeExclusionReason.SystemIdentity &&
                (currentPerson is null || currentPerson.MergedIntoId is not null || !currentPerson.ReportEnabled ||
                    NoticeRecipientSafety.RequiresReview(batch, recipient, recipientEvidence) ||
                    NoticeRecipientSafety.TemporarilyUnavailable(recipient, recipientEvidence, clock.GetUtcNow(), batch)))
            {
                alreadyPrepared++;
                continue;
            }
            if (reason != NoticeExclusionReason.None)
            {
                if (reason == NoticeExclusionReason.MissingEmail && NoticeRecipientSafety.RequiresReview(batch with { NoticeExclusions = [] }, recipient, recipientEvidence))
                {
                    throw new ReportingException("A captured recipient’s identity or access changed. Review that obligation before excluding a missing email.", 409);
                }
                if (reason == NoticeExclusionReason.SystemIdentity)
                {
                    excludedSystem++;
                }
                else
                {
                    excludedMissingEmail++;
                }
                if (previous.Length == 1 && previous[0].Status == DeliveryStatus.Excluded && ledger.Any(entry => entry.PersonId == recipient))
                {
                    continue;
                }
                if (previous.Length > 1 || previous.Any(delivery => delivery.Id != deliveryId ||
                    delivery.Status is not (DeliveryStatus.Queued or DeliveryStatus.Failed) || delivery.SmtpAttemptCount != 0 ||
                    delivery.SmtpAttemptedAt is not null || delivery.SentAt is not null))
                {
                    throw new ReportingException("A recipient cannot be excluded because prior sending was attempted or cannot be ruled out. Review the existing delivery; it was not changed.", 409);
                }
                var at = clock.GetUtcNow();
                var excluded = (previous.SingleOrDefault() ?? new ReportDelivery
                {
                    Id = deliveryId,
                    BatchId = batch.Id,
                    BatchRevision = batch.Revision,
                    PersonId = recipient,
                    CreatedAt = at,
                    SmtpAttemptCount = 0
                }) with
                {
                    Status = DeliveryStatus.Excluded,
                    RecipientName = people[recipient].Name,
                    ExclusionReason = reason,
                    ExcludedAt = at,
                    Error = reason == NoticeExclusionReason.SystemIdentity
                        ? "Excluded before SMTP: this captured profile is a provider system identity."
                        : "Excluded before SMTP: this captured recipient has no usable email address."
                };
                ledger.Add(new(recipient, reason, batch.Revision, deliveryId, at));
                pendingExclusions.Add(deliveryId, excluded);
                changes.Add(ModelJson.Change(excluded));
                changes.Add(ModelJson.Change(new AuditEntry
                {
                    Id = Guid.NewGuid().ToString("N"),
                    At = at,
                    Actor = actor,
                    Action = "notice.recipient.excluded",
                    Detail = JsonSerializer.Serialize(new { BatchId = batch.Id, batch.Revision, PersonId = recipient, ProfileName = people[recipient].Name, Reason = reason, DeliveryId = deliveryId, SmtpAttempts = 0 }, ModelJson.Options)
                }));
                continue;
            }
            if (ledger.Any(entry => entry.PersonId == recipient))
            {
                throw new ReportingException("A previously excluded recipient is now eligible or changed. Review the captured obligation and prepare a new notice revision.", 409);
            }
            var report = reports.SingleOrDefault(report => report.PersonId == recipient) ??
                throw new ReportingException("A captured recipient was changed. Review recipients before sending.", 409);
            ValidateReport(report);
            if (PersonEmail.Normalize(report.Email) is null || report.Warnings.Any(warning => warning.Contains("library access", StringComparison.Ordinal)))
            {
                throw new ReportingException("Every human recipient needs a usable email and verified selected library access.", 409);
            }
            if (previous.Length > 0 && (previous[0].Status != DeliveryStatus.ReviewRequired || !disposition.ReviewAcknowledged))
            {
                if (previous[0].Status != DeliveryStatus.ReviewRequired || disposition.Disposition != "eligible")
                {
                    alreadyPrepared++;
                    continue;
                }
            }
            if (string.IsNullOrWhiteSpace(settings.Smtp.Host))
            {
                throw NoticePreparationErrors.Create("Configure SMTP before sending notices. HTML and CSV exports are also available.",
                    new(NoticePreparationKind.PreparationConflict, NoticePreparationReason.SmtpNotConfigured, null, NoticePreparationAction.OpenSettings), statusCode: 400);
            }
            var applicationUrl = _runtime.ResolveApplicationUrl(settings.ApplicationUrl);
            if (string.IsNullOrWhiteSpace(applicationUrl))
            {
                applicationUrl = requestBase ?? "";
            }
            PublicNoticeIssue? issue = null;
            var currentCapture = disposition.ReviewAcknowledged ? null : CurrentNoticeScopeCaptureBinding.Create(batch, people[recipient], requirements,
                clock.GetUtcNow());
            if (report.Requested.Length + report.Other.Length > 0)
            {
                try
                {
                    _ = PublicNoticeService.ApplicationRoot(applicationUrl);
                }
                catch (ReportingException exception)
                {
                    throw NoticePreparationErrors.Create("Configure a trusted public application URL before preparing recipient links. Nothing was queued.",
                        new(NoticePreparationKind.PreparationConflict, NoticePreparationReason.PublicUrlUnavailable, null, NoticePreparationAction.OpenSettings), exception, exception.StatusCode);
                }
                issue = _notices.Issue(batch, people[recipient], report, allowKeepRequests: true, applicationUrl: applicationUrl,
                    acknowledgement: disposition.ReviewAcknowledged ? acknowledgementByPerson[recipient] : null, currentCapture: currentCapture);
                changes.Add(ModelJson.Change(issue.Grant));
                changes.AddRange(issue.Items.Select(ModelJson.Change));
            }
            var email = NoticeEmail.Create(report, _runtime.EmailItemLimit, issue is null ? null : PublicNoticeService.Link(applicationUrl, issue.Token, issue.KeepProof), issue?.KeepProof is not null);
            var html = await _renderer.RenderEmailAsync(email, applicationUrl, ct).ConfigureAwait(false);
            var delivery = new ReportDelivery
            {
                Id = deliveryId,
                BatchId = batch.Id,
                BatchRevision = batch.Revision,
                PersonId = recipient,
                RecipientName = people[recipient].Name,
                RecipientAcknowledgementId = issue?.Grant.RecipientAcknowledgementId,
                RecipientAcknowledgementScope = issue?.Grant.RecipientAcknowledgementScope,
                CurrentNoticeScopeCapture = currentCapture,
                Recipient = report.Email!,
                Subject = "Planned library cleanup · " + batch.Name,
                NoticeContentCiphertext = _notices.ProtectMail(new NoticeMailContent(html, email.Text, issue?.Token, issue?.KeepProof)),
                PublicNoticeGrantId = issue?.Grant.Id,
                LibraryAccessRequirements = report.Requested.Concat(report.Other).Select(item => item.AuthorizedLibraryIds).Where(ids => ids.Length > 0).ToArray(),
                NoticePreferenceFingerprint = NoticeTokens.Preferences(people[recipient]),
                CreatedAt = clock.GetUtcNow(),
                Status = DeliveryStatus.Queued,
                SmtpAttemptCount = 0
            };
            queued.Add(delivery);
            changes.Add(ModelJson.Change(delivery));
        }
        var reviewedBatch = batch with { NoticeExclusions = ledger.ToArray() };
        var prepared = changes.Where(change => change.Type == nameof(ReportDelivery))
            .Select(change => JsonSerializer.Deserialize<ReportDelivery>(change.Json!, ModelJson.Options)!).ToArray();
        var complete = expectedDeliveries.Where(delivery => prepared.All(update => update.Id != delivery.Id)).Concat(prepared).ToArray();
        NoticeRecipientSafety.ValidatePreparedQueue(reviewedBatch, prepared, complete, snapshot.Connections, snapshot.Users, snapshot.People,
            requirements, clock.GetUtcNow(), capture.Acknowledgements, capture.RevokedAcknowledgementIds);
        var result = new NoticeQueueResult(queued.Count, excludedSystem, excludedMissingEmail, alreadyPrepared,
            excludedSystem + excludedMissingEmail + excludedCurrentFacts == batch.NoticeRecipientIds.Distinct(StringComparer.Ordinal).Count())
        {
            NotNotified = excludedCurrentFacts
        };
        if (pendingExclusions.Count > 0)
        {
            changes.Add(ModelJson.Change(reviewedBatch));
        }
        changes.Add(ModelJson.Change(new AuditEntry
        {
            Id = Guid.NewGuid().ToString("N"),
            At = clock.GetUtcNow(),
            Actor = actor,
            Action = "reports.queued",
            Detail = JsonSerializer.Serialize(new { BatchId = batch.Id, batch.Revision, result.Queued, result.ExcludedSystem, result.ExcludedMissingEmail, result.AlreadyPrepared, result.ReviewRequired }, ModelJson.Options)
        }));
        using (await _gate.EnterAccountChangeAsync(ct).ConfigureAwait(false))
        {
            using var planClaim = await coordinator.EnterAsync(id, ct).ConfigureAwait(false);
            return await outbox.QueuePreparedAsync(batch, settings, expectedDeliveries, changes.ToArray(), ct).ConfigureAwait(false);
        }
    }

    private static bool CanAutomaticallyNotNotify(NoticeRecipientStatus disposition, ReportDelivery[] previous)
    {
        // A system marker without corroborating account evidence could still represent
        // a human recipient. Keep that obligation open for review.
        if (disposition.Reason == "identityUnverified" || disposition.HasDeliveryHistory || previous.Length > 1)
        {
            return false;
        }
        if (previous.Length == 0)
        {
            return true;
        }
        var held = previous[0];
        return held.Status == DeliveryStatus.ReviewRequired && held.SmtpAttemptCount == 0 && held.SmtpAttemptedAt is null &&
            held.SmtpClaimId is null && held.SentAt is null && held.PublicNoticeGrantId is null &&
            held.RecipientAcknowledgementId is null && held.CurrentNoticeScopeCapture is null &&
            held.NoticeContentCiphertext.Length == 0 && held.Html.Length == 0 && held.Subject.Length == 0 && held.Recipient.Length == 0 &&
            held.NextAttemptAt is null;
    }

    /// <summary>Submits explicitly queued notices once and retains uncertain outcomes without automatic retries.</summary>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>A task that completes when the operation finishes.</returns>
    public async Task SendQueuedAsync(CancellationToken ct)
    {
        await outbox.RecoverExpiredAsync(clock.GetUtcNow(), ct).ConfigureAwait(false);
        var settings = await _store.ReadAsync<AppSettings>("settings", ct).ConfigureAwait(false) ?? new();
        NoticeRecipientEvidence? recipientPeople = null;
        var smtpLease = new SmtpDispatchLease(_store, clock, _runtime.SmtpDelivery);
        foreach (var candidate in await outbox.DueAsync(clock.GetUtcNow(), 25, ct).ConfigureAwait(false))
        {
            var owner = await smtpLease.TryAcquireAsync(ct).ConfigureAwait(false);
            if (owner is null)
            {
                break;
            }
            DateTimeOffset? deferUntil = null;
            try
            {
                var delivery = candidate;
                using (await _gate.EnterAccountChangeAsync(ct).ConfigureAwait(false))
                {
                    using var planClaim = await coordinator.EnterAsync(delivery.BatchId, ct).ConfigureAwait(false);
                    var batch = await _cleanup.RequiredAsync(delivery.BatchId, ct).ConfigureAwait(false);
                    if (batch.Status is not (BatchStatus.Notices or BatchStatus.Waiting) || batch.Revision != delivery.BatchRevision || batch.CancellationRequestedAt is not null || batch.DeleteAfter <= clock.GetUtcNow())
                    {
                        await SetUnclaimedStateAsync(delivery, owner, DeliveryStatus.Cancelled,
                            "This plan, notice revision or original waiting deadline is no longer active. No email was sent.", null, ct).ConfigureAwait(false);
                        continue;
                    }
                    var facts = await _queries.NoticeRecipientFactsAsync(delivery.PersonId, ct).ConfigureAwait(false);
                    recipientPeople = NoticeRecipientSafety.Classify(facts.Connections, facts.Accounts, facts.People);
                    var currentAcknowledgement = delivery.RecipientAcknowledgementId is not null &&
                        recipientPeople.People.TryGetValue(delivery.PersonId, out var acknowledgedPerson) &&
                        NoticeRecipientSafety.AcknowledgedDelivery(batch, acknowledgedPerson, delivery,
                            await NoticeRecipientSafety.AcknowledgementsAsync(_store, batch, ct).ConfigureAwait(false), clock.GetUtcNow());
                    var currentScope = recipientPeople.People.TryGetValue(delivery.PersonId, out var currentScopePerson) &&
                        CurrentNoticeScopeCaptureBinding.Valid(delivery.CurrentNoticeScopeCapture, batch, currentScopePerson, clock.GetUtcNow()) &&
                        LibraryAccessRules.RequirementsAvailable(currentScopePerson, delivery.LibraryAccessRequirements, clock.GetUtcNow());
                    if (delivery.CurrentNoticeScopeCapture is { } capturedScope &&
                        await _store.ReadAsync<CurrentNoticeScopeCaptureRevocation>(CurrentNoticeScopeCaptureBinding.RevocationId(capturedScope), ct).ConfigureAwait(false) is not null)
                    {
                        await SetUnclaimedStateAsync(delivery, owner, DeliveryStatus.Failed,
                            "The captured privacy or identity epoch changed after preparation. This notice was not sent; prepare a new notice revision after reviewing current facts.", null, ct).ConfigureAwait(false);
                        continue;
                    }
                    if (delivery.RecipientAcknowledgementId is not null && !currentAcknowledgement ||
                        !currentAcknowledgement && !currentScope && NoticeRecipientSafety.RequiresReview(batch, delivery.PersonId, recipientPeople))
                    {
                        await SetUnclaimedStateAsync(delivery, owner, DeliveryStatus.Failed,
                            "The captured recipient identity or library access changed. Review recipients before any new submission; no email was sent.", null, ct).ConfigureAwait(false);
                        continue;
                    }
                    if (!recipientPeople.People.TryGetValue(delivery.PersonId, out var currentRecipient) || currentRecipient.MergedIntoId is not null ||
                        !NoticeTokens.Equal(delivery.NoticePreferenceFingerprint, NoticeTokens.Preferences(currentRecipient)))
                    {
                        await SetUnclaimedStateAsync(delivery, owner, DeliveryStatus.Failed,
                            "The captured recipient or privacy preferences changed. Review recipients; no email was sent.", null, ct).ConfigureAwait(false);
                        continue;
                    }
                    if (!LibraryAccessRules.RequirementsAvailable(currentRecipient, delivery.LibraryAccessRequirements, clock.GetUtcNow()))
                    {
                        await SetUnclaimedStateAsync(delivery, owner, DeliveryStatus.Paused,
                            "Library permission verification is temporarily unavailable. No email was attempted; sending resumes only after the same current access is verified.",
                            clock.GetUtcNow().AddSeconds(30), ct).ConfigureAwait(false);
                        continue;
                    }
                    if (!NoticeRetryPolicy.HasSafeAttemptHistory(delivery) || NoticeRetryPolicy.CycleAttemptCount(delivery) is null)
                    {
                        await SetUnclaimedStateAsync(delivery, owner, DeliveryStatus.Uncertain,
                            "Historical SMTP attempt evidence is unavailable. Verify delivery manually; this notice will not be retried automatically.", null, ct).ConfigureAwait(false);
                        continue;
                    }
                    if (delivery.SmtpAttemptCount == int.MaxValue || NoticeRetryPolicy.CycleAttemptCount(delivery) >= _runtime.SmtpDelivery.MaximumAttempts)
                    {
                        await SetUnclaimedStateAsync(delivery, owner, DeliveryStatus.Failed,
                            "The automatic retry cycle has ended without acceptance. Review the failure and explicitly retry failed notices to start a new bounded cycle before the original deadline.", null, ct).ConfigureAwait(false);
                        continue;
                    }
                    settings = await _store.ReadAsync<AppSettings>("settings", ct).ConfigureAwait(false) ?? new();
                    if (string.IsNullOrWhiteSpace(settings.Smtp.Host))
                    {
                        await SetUnclaimedStateAsync(delivery, owner, DeliveryStatus.Failed,
                            "Email is not configured. Configure SMTP, then explicitly retry this failed notice. No email was sent.", null, ct).ConfigureAwait(false);
                        continue;
                    }
                    if (!await _queries.ReportIdentitiesVerifiedAsync(batch.Id, ct).ConfigureAwait(false))
                    {
                        throw new ReportingException("A planned identity could not be verified. Refresh and review the plan before sending notices.", 409);
                    }
                    var claimed = await outbox.TryClaimAsync(delivery, owner, clock.GetUtcNow(), _runtime.SmtpDelivery.MaximumAttempts, ct).ConfigureAwait(false);
                    if (claimed is null)
                    {
                        continue;
                    }
                    delivery = claimed;
                }
                try
                {
                    await smtpSession.SubmitAsync(owner, token => _sender.SendAsync(delivery, settings.Smtp, token), ct).ConfigureAwait(false);
                }
                catch (SmtpSubmissionException exception)
                {
                    var now = clock.GetUtcNow();
                    var currentBatch = await _store.ReadAsync<CleanupBatch>(delivery.BatchId, CancellationToken.None).ConfigureAwait(false);
                    var next = exception.Temporary ? NoticeRetryPolicy.NextAttemptAt(now, _runtime.SmtpDelivery,
                        NoticeRetryPolicy.CycleAttemptCount(delivery)!.Value, exception.RetryAfter, currentBatch?.DeleteAfter) : null;
                    delivery.Status = next is null ? DeliveryStatus.Failed : DeliveryStatus.Deferred;
                    delivery.NextAttemptAt = next;
                    delivery.SmtpStatusCode = exception.SmtpCode;
                    delivery.SmtpFailureReason = exception.Reason;
                    delivery.Error = NoticeRetryPolicy.Message(exception) + (next is null
                        ? " No automatic retry is scheduled. Review this failed notice before retrying."
                        : " A safe automatic retry is scheduled; SMTP did not accept this attempt.");
                    if (exception.Temporary)
                    {
                        deferUntil = smtpLease.CooldownUntil(exception.RetryAfter);
                        if (next > deferUntil)
                        {
                            deferUntil = next;
                        }
                    }
                    _logger.LogWarning(await _diagnostics.SanitizeAsync(exception).ConfigureAwait(false),
                        "SMTP rejected delivery {DeliveryId} for batch {BatchId} at attempt {Attempt}; next attempt {NextAttemptAt}.",
                        delivery.Id, delivery.BatchId, delivery.SmtpAttemptCount, next);
                    await RecordSmtpOutcomeAsync(delivery, owner).ConfigureAwait(false);
                    continue;
                }
                catch (Exception ex)
                {
                    // A send may have reached SMTP even when the caller is cancelled or a defect escapes.
                    var expectedFailure = ex is ReportingException or IOException ||
                        ex is OperationCanceledException && !ct.IsCancellationRequested;
                    if (expectedFailure)
                    {
                        _logger.LogWarning(await _diagnostics.SanitizeAsync(ex).ConfigureAwait(false),
                            "SMTP did not confirm report delivery {DeliveryId} for batch {BatchId}; automatic retries are disabled.", delivery.Id, delivery.BatchId);
                    }
                    delivery.Status = DeliveryStatus.Uncertain;
                    delivery.Error = "SMTP did not confirm acceptance. Verify delivery before sending again; automatic retries are disabled.";
                    await RecordSmtpOutcomeAsync(delivery, owner).ConfigureAwait(false);
                    if (!expectedFailure)
                    {
                        throw;
                    }
                    continue;
                }
                delivery.Status = DeliveryStatus.Accepted;
                delivery.SentAt = clock.GetUtcNow();
                await RecordSmtpOutcomeAsync(delivery, owner).ConfigureAwait(false);
            }
            finally
            {
                await smtpLease.ReleaseAsync(owner, deferUntil, CancellationToken.None).ConfigureAwait(false);
            }
        }
        using var completionLease = await _gate.EnterAccountChangeAsync(ct).ConfigureAwait(false);
        var state = await _store.ReadAsync<SmtpDispatchState>(SmtpDispatchLease.StateId, ct).ConfigureAwait(false);
        var candidates = await outbox.CompletionCandidatesAsync(state?.CompletionCursor, 25, ct).ConfigureAwait(false);
        if (candidates.Length == 0)
        {
            if (state?.CompletionCursor is not null)
            {
                await _store.MutateAsync<SmtpDispatchState>(SmtpDispatchLease.StateId,
                    current => current is null ? null : current with { CompletionCursor = null }, ct).ConfigureAwait(false);
            }
            return;
        }
        recipientPeople = await NoticeRecipientSafety.PeopleAsync(_store, ct).ConfigureAwait(false);
        foreach (var candidate in candidates)
        {
            var batch = await _cleanup.RequiredAsync(candidate.Batch.Id, ct).ConfigureAwait(false);
            if (batch.Status != BatchStatus.Notices || batch.Revision != candidate.Batch.Revision || batch.NoticesCompletedAt is not null ||
                await _cleanup.IsCancellationRequestedAsync(batch, ct).ConfigureAwait(false) ||
                !await NoticeRecipientSafety.CurrentReadinessAsync(_store, batch, recipientPeople, clock.GetUtcNow(), ct).ConfigureAwait(false))
            {
                continue;
            }
            await workflow.CompleteNoticesUnlockedAsync(batch, "smtp", ct, candidate.AcceptedAt, ignoreCancellation: true).ConfigureAwait(false);
        }
        await _store.MutateAsync<SmtpDispatchState>(SmtpDispatchLease.StateId,
            current => (current ?? new() { Id = SmtpDispatchLease.StateId }) with { CompletionCursor = candidates[^1].Batch.Id }, ct).ConfigureAwait(false);
    }

    /// <summary>Explicitly requeues only a known failed notice within the current original lifetime; uncertain acceptance is never resent here.</summary>
    public async Task RetryAsync(string id, string actor, CancellationToken ct)
    {
        using var lease = await _gate.EnterAccountChangeAsync(ct).ConfigureAwait(false);
        var delivery = await _store.ReadAsync<ReportDelivery>(id, ct).ConfigureAwait(false) ?? throw new ReportingException("Notice not found.", 404);
        using var claim = await coordinator.EnterAsync(delivery.BatchId, ct).ConfigureAwait(false);
        var batch = await _cleanup.RequiredAsync(delivery.BatchId, ct).ConfigureAwait(false);
        await RetryFailedUnlockedAsync([delivery], batch, actor, ct).ConfigureAwait(false);
    }

    /// <summary>Reviews one explicit bounded failed-only batch without queuing mail or changing capabilities.</summary>
    /// <param name="id">The current captured plan.</param>
    /// <param name="afterId">An optional explicit continuation from the previous review.</param>
    /// <param name="ct">Caller cancellation.</param>
    /// <returns>Exact eligible and blocked recipients plus a snapshot fingerprint.</returns>
    public async Task<NoticeRetryReview> ReviewFailedAsync(string id, string? afterId, CancellationToken ct)
    {
        using var lease = await _gate.EnterAccountChangeAsync(ct).ConfigureAwait(false);
        using var claim = await coordinator.EnterAsync(id, ct).ConfigureAwait(false);
        var batch = await _cleanup.RequiredAsync(id, ct).ConfigureAwait(false);
        return (await PrepareFailedReviewAsync(batch, afterId, ct).ConfigureAwait(false)).Review;
    }

    /// <summary>Atomically queues only the current eligible subset from one explicitly confirmed failed review.</summary>
    /// <param name="id">The unchanged plan.</param>
    /// <param name="revision">The displayed plan revision.</param>
    /// <param name="fingerprint">The exact displayed failed-review fingerprint.</param>
    /// <param name="afterId">The same explicit review continuation.</param>
    /// <param name="actor">The authenticated administrator audit identity.</param>
    /// <param name="ct">Caller cancellation.</param>
    /// <returns>Queue counts without waiting for SMTP.</returns>
    public async Task<NoticeRetryQueueResult> RetryFailedBatchAsync(string id, int revision, string fingerprint, string? afterId, string actor, CancellationToken ct)
    {
        using var lease = await _gate.EnterAccountChangeAsync(ct).ConfigureAwait(false);
        using var claim = await coordinator.EnterAsync(id, ct).ConfigureAwait(false);
        var batch = await _cleanup.RequiredAsync(id, ct).ConfigureAwait(false);
        if (batch.Revision != revision)
        {
            throw new ReportingException("The notice revision changed. Review failed recipients again; nothing was queued.", 409);
        }
        var preparation = await PrepareFailedReviewAsync(batch, afterId, ct).ConfigureAwait(false);
        if (!NoticeTokens.Equal(preparation.Review.Fingerprint, fingerprint) || preparation.Eligible.Length == 0)
        {
            throw new ReportingException("The reviewed failed set or its eligibility changed. Review current failures again; nothing was queued.", 409);
        }
        var count = await outbox.RetryFailedAsync(preparation.Eligible, batch, actor, ct).ConfigureAwait(false);
        return new(count, preparation.Review.BlockedCount, preparation.Review.RemainingFailedCount, preparation.Review.NextAfterId);
    }

    private async Task<(NoticeRetryReview Review, ReportDelivery[] Eligible)> PrepareFailedReviewAsync(CleanupBatch batch, string? afterId, CancellationToken ct)
    {
        await EnsureRetrySettingsAsync(batch, ct).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        if (batch.Status is not (BatchStatus.Notices or BatchStatus.Waiting) || batch.NoticesStartedAt is null || batch.DeleteAfter <= now)
        {
            throw new ReportingException("Only current Notices or Waiting failures before the original deadline can be retried.", 409);
        }
        var failed = await outbox.FailedBatchAsync(batch.Id, batch.Revision, afterId, ct).ConfigureAwait(false);
        var people = await NoticeRecipientSafety.PeopleAsync(_store, ct).ConfigureAwait(false);
        var reports = failed.Items.Length == 0 ? new Dictionary<string, RecipientReport>(StringComparer.Ordinal) :
            (await _queries.CapturedNoticeReportsAsync(batch.Id, ct, failed.Items.Select(delivery => delivery.PersonId).Distinct(StringComparer.Ordinal).ToArray()).ConfigureAwait(false))
                .ToDictionary(report => report.PersonId, StringComparer.Ordinal);
        var physical = failed.Items.Length == 0 || await _queries.NoticeReviewSelectionVerifiedAsync(batch.Id, ct).ConfigureAwait(false);
        var items = new List<NoticeRetryItem>();
        var eligible = new List<ReportDelivery>();
        foreach (var delivery in failed.Items)
        {
            var problem = physical ? await CurrentRetryProblemAsync(delivery, batch, people, reports, now, ct).ConfigureAwait(false) :
                "The frozen physical or source selection changed. Review this plan; retry cannot widen or replace its prepared notice.";
            var person = people.People.GetValueOrDefault(delivery.PersonId);
            var name = person is { MergedIntoId: null } && !string.IsNullOrWhiteSpace(person.Name) ? person.Name :
                !string.IsNullOrWhiteSpace(delivery.RecipientName) ? delivery.RecipientName : person?.Name ?? "Former recipient";
            items.Add(new(delivery.Id, name, delivery.Recipient, problem is null, problem));
            if (problem is null)
            {
                eligible.Add(delivery);
            }
        }
        var fingerprint = CleanupActions.Hash(new
        {
            Domain = "lensarr.notice.failed-retry.v1",
            Batch = ModelJson.Change(batch).Json,
            After = afterId ?? "",
            Envelopes = failed.Items.Select(delivery => ModelJson.Change(delivery).Json).ToArray(),
            Decisions = items.ToArray()
        });
        var review = new NoticeRetryReview(batch.Id, batch.Revision, [.. items], eligible.Count, items.Count - eligible.Count,
            failed.Remaining, failed.Remaining > 0 ? failed.Items[^1].Id : null, fingerprint);
        return (review, [.. eligible]);
    }

    private async Task<int> RetryFailedUnlockedAsync(ReportDelivery[] deliveries, CleanupBatch batch, string actor, CancellationToken ct)
    {
        await EnsureRetrySettingsAsync(batch, ct).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        foreach (var delivery in deliveries)
        {
            var blocker = NoticeRetryRules.Blocker(delivery, batch, now);
            if (blocker is not null)
            {
                throw new ReportingException(NoticeRetryRules.Message(blocker), 409);
            }
        }
        var people = await NoticeRecipientSafety.PeopleAsync(_store, ct).ConfigureAwait(false);
        var reports = (await _queries.CapturedNoticeReportsAsync(batch.Id, ct, deliveries.Select(delivery => delivery.PersonId).Distinct(StringComparer.Ordinal).ToArray()).ConfigureAwait(false))
            .ToDictionary(report => report.PersonId, StringComparer.Ordinal);
        foreach (var delivery in deliveries)
        {
            var problem = await CurrentRetryProblemAsync(delivery, batch, people, reports, now, ct).ConfigureAwait(false);
            if (problem is not null)
            {
                throw new ReportingException(problem, 409);
            }
        }
        return await outbox.RetryFailedAsync(deliveries, batch, actor, ct).ConfigureAwait(false);
    }

    private async Task EnsureRetrySettingsAsync(CleanupBatch batch, CancellationToken ct)
    {
        if (_runtime.DemoMode)
        {
            throw new ReportingException("Email submission is disabled in demo mode.");
        }
        await _cleanup.ThrowIfCancelledAsync(batch, ct).ConfigureAwait(false);
        var settings = await _store.ReadAsync<AppSettings>("settings", ct).ConfigureAwait(false) ?? new();
        if (string.IsNullOrWhiteSpace(settings.Smtp.Host))
        {
            throw new ReportingException("Configure SMTP before retrying failed notices. Nothing was queued.", 409);
        }
    }

    private async Task<string?> CurrentRetryProblemAsync(ReportDelivery delivery, CleanupBatch batch, NoticeRecipientEvidence people,
        IReadOnlyDictionary<string, RecipientReport> reports, DateTimeOffset now, CancellationToken ct)
    {
        var blocker = NoticeRetryRules.Blocker(delivery, batch, now);
        if (blocker is not null)
        {
            return NoticeRetryRules.Message(blocker);
        }
        var acknowledged = delivery.RecipientAcknowledgementId is not null && people.People.TryGetValue(delivery.PersonId, out var approvedPerson) &&
            NoticeRecipientSafety.AcknowledgedDelivery(batch, approvedPerson, delivery,
                await NoticeRecipientSafety.AcknowledgementsAsync(_store, batch, ct).ConfigureAwait(false), now);
        var currentScope = delivery.CurrentNoticeScopeCapture is { } capture &&
            people.People.TryGetValue(delivery.PersonId, out var capturedPerson) &&
            CurrentNoticeScopeCaptureBinding.Valid(capture, batch, capturedPerson, now) &&
            await _store.ReadAsync<CurrentNoticeScopeCaptureRevocation>(CurrentNoticeScopeCaptureBinding.RevocationId(capture), ct).ConfigureAwait(false) is null;
        if (!people.People.TryGetValue(delivery.PersonId, out var recipient) || recipient.MergedIntoId is not null ||
            delivery.RecipientAcknowledgementId is not null && !acknowledged ||
            delivery.CurrentNoticeScopeCapture is not null && !currentScope ||
            !acknowledged && !currentScope && NoticeRecipientSafety.RequiresReview(batch, delivery.PersonId, people) ||
            !NoticeTokens.Equal(delivery.NoticePreferenceFingerprint, NoticeTokens.Preferences(recipient)) ||
            !LibraryAccessRules.RequirementsAvailable(recipient, delivery.LibraryAccessRequirements, now) ||
            !reports.TryGetValue(delivery.PersonId, out var report) || report.Email != delivery.Recipient || report.IdentityVerificationFailed)
        {
            return "Current recipient identity, privacy or library access cannot be verified. Review People and the captured plan; nothing was queued.";
        }
        NoticeMailContent original;
        try
        {
            original = _notices.ReadMail(delivery.NoticeContentCiphertext);
        }
        catch (ReportingException exception)
        {
            _logger.LogWarning(await _diagnostics.SanitizeAsync(exception).ConfigureAwait(false), "Original notice envelope {DeliveryId} is unavailable for explicit failed retry review.", delivery.Id);
            return NoticeRetryRules.Message("preparedMessageUnavailable");
        }
        if (delivery.PublicNoticeGrantId is { } grantId)
        {
            var access = original.Token is null ? null : await _notices.AccessAsync(original.Token, ct).ConfigureAwait(false);
            if (access is null || access.Grant.Id != grantId || access.Grant.PersonId != delivery.PersonId ||
                access.Grant.BatchId != batch.Id || access.Grant.Revision != batch.Revision ||
                access.Grant.KeepProofHash.Length > 0 && !PublicNoticeKeepService.Authorized(access.Grant, original.KeepProof))
            {
                return "The original private notice capability is unavailable or no longer current. Review delivery history; retry cannot issue a replacement link.";
            }
        }
        else if (original.Token is not null || original.KeepProof is not null)
        {
            return "The prepared message has no matching captured capability. Review delivery history; nothing was queued.";
        }
        return null;
    }

    private Task<bool> SetUnclaimedStateAsync(ReportDelivery expected, string owner, DeliveryStatus status, string error, DateTimeOffset? next, CancellationToken ct) =>
        outbox.UpdateUnclaimedAsync(expected, expected with { Status = status, Error = error, NextAttemptAt = next }, owner, clock.GetUtcNow(), ct);

    private async Task RecordSmtpOutcomeAsync(ReportDelivery delivery, string owner)
    {
        using var lease = await _gate.EnterAccountChangeAsync(CancellationToken.None).ConfigureAwait(false);
        using var claim = await coordinator.EnterAsync(delivery.BatchId, CancellationToken.None).ConfigureAwait(false);
        // SMTP acceptance is a historical fact even if cancellation or privacy changed during the in-flight call.
        // Completion separately rereads current authorization and never advances a cancelled or changed plan.
        if (!await outbox.CompleteClaimAsync(delivery, owner, clock.GetUtcNow(), CancellationToken.None).ConfigureAwait(false))
        {
            _logger.LogWarning("SMTP outcome for delivery {DeliveryId} could not replace a different or terminal claim; manual verification is required.", delivery.Id);
        }
    }

    /// <summary>Marks interrupted sends uncertain so a restart cannot silently send the notice twice.</summary>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>A task that completes when the operation finishes.</returns>
    public async Task RecoverAsync(CancellationToken ct)
    {
        while (await outbox.RecoverExpiredAsync(clock.GetUtcNow(), ct).ConfigureAwait(false) == 100)
        {
            ct.ThrowIfCancellationRequested();
        }
    }

    /// <summary>Renders an entitled HTML notice through the host's view engine.</summary>
    /// <param name="report">The recipient-specific, entitled removal notice.</param>
    /// <param name="applicationUrl">The public application root for authenticated preservation links.</param>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>Standalone HTML produced by the configured MVC report renderer.</returns>
    public Task<string> RenderHtmlAsync(RecipientReport report, string applicationUrl, CancellationToken ct)
    {
        ValidateReport(report);
        return _renderer.RenderAsync(report, _runtime.ResolveApplicationUrl(applicationUrl), ct);
    }

    /// <summary>Renders a recipient CSV export with formula-safe cell values.</summary>
    /// <param name="report">The recipient-specific, entitled removal notice.</param>
    /// <returns>CSV text separating requested and other planned items.</returns>
    public static string RenderCsv(RecipientReport report)
    {
        ValidateReport(report);
        var result = new StringBuilder("Section,Title,Reason,Estimated bytes,Request context\r\n");
        foreach (var item in report.Requested.Select(x => (Section: "Related to your requests", Item: x))
            .Concat(report.Other.Select(x => (Section: "Other planned items", Item: x))))
        {
            result.AppendJoin(',', new[] { item.Section, item.Item.Title, item.Item.Reason,
                item.Item.EstimatedBytes?.ToString() ?? "", item.Item.RequestContext ?? "" }.Select(CsvCell)).Append("\r\n");
        }
        return result.ToString();
    }

    /// <summary>Verifies frozen alias identities once against a coherent current inventory without recipient entitlements.</summary>
    /// <param name="batch">The frozen cleanup targets.</param>
    /// <param name="snapshot">Current bounded inventory and connections.</param>
    /// <returns>Target keys whose identity is missing or cannot be verified.</returns>
    public static HashSet<string> UnverifiedIdentities(CleanupBatch batch, LibrarySnapshot snapshot)
    {
        var failed = new HashSet<string>();
        foreach (var target in batch.Targets.Where(target => target.Status == TargetStatus.Pending))
        {
            var titleKey = target.ParentTitleKey ?? CleanupScopes.ParentKey(target.ItemKey);
            var item = snapshot.Titles.SingleOrDefault(title => title.Key == titleKey || title.Aliases.Contains(titleKey));
            if (item is null)
            {
                failed.Add(target.ItemKey);
                continue;
            }
            if (item.Key == titleKey)
            {
                continue;
            }
            var currentRoots = snapshot.Sources.Where(source => item.Sources.Any(root => root.Id == source.Id) &&
                source.Available && snapshot.Connections.Any(connection => connection.Enabled && connection.Id == source.ConnectionId)).ToArray();
            var selectedRoots = currentRoots.Where(source => target.SourceItemIds.Contains(source.Id)).ToArray();
            if (item.Kind != MediaKind.Movie || target.ScopeKind != CleanupScopeKind.WholeTitle ||
                string.IsNullOrWhiteSpace(target.Fingerprint) || selectedRoots.Length != target.SourceItemIds.Length || selectedRoots.Length == 0)
            {
                failed.Add(target.ItemKey);
                continue;
            }
            var frozenRoot = item with { Key = titleKey, Sources = currentRoots, Leaves = currentRoots };
            var verified = CleanupScopes.Build(frozenRoot, selectedRoots, selectedRoots, snapshot.Connections, target.ScopeKind, target.SeasonNumber, target.EpisodeNumber);
            if (verified.Fingerprint != target.Fingerprint || verified.ScopeReasons.Length > 0)
            {
                failed.Add(target.ItemKey);
            }
        }
        return failed;
    }

    private static void ValidateReport(RecipientReport report)
    {
        if (report.IdentityVerificationFailed)
        {
            throw new ReportingException("A planned identity could not be verified. Refresh and review the plan before exporting or sending notices.", 409);
        }
    }

    /// <summary>Escapes CSV text and neutralizes spreadsheet formula prefixes.</summary>
    /// <param name="text">Cell text that must be escaped and neutralized for spreadsheet formula safety.</param>
    /// <returns>A quoted, formula-safe CSV cell.</returns>
    public static string CsvCell(string text)
    {
        if (text.Length > 0 && "=+-@\t\r\n".Contains(text[0]))
        {
            text = "'" + text;
        }
        return "\"" + text.Replace("\"", "\"\"") + "\"";
    }
}
