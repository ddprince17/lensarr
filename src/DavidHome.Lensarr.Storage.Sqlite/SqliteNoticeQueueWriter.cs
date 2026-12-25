using System.Globalization;
using System.Text.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>Conditional notice preparation only; never overwrites a delivery claim or issues a partial capability set.</summary>
/// <param name="path">The canonical reporting database.</param>
/// <param name="clock">The authoritative commit-time clock.</param>
/// <param name="signal">Optional post-commit UX wakeups, never authority.</param>
internal sealed class SqliteNoticeQueueWriter(string path, TimeProvider clock, NoticeChangeSignal? signal)
{
    internal async Task<NoticeQueueResult> CommitAsync(CleanupBatch expectedBatch, AppSettings expectedSettings, ReportDelivery[] expectedDeliveries, StoredChange[] changes, CancellationToken ct)
    {
        if (changes.Any(change => change.Json is null || change.Type is not (nameof(ReportDelivery) or nameof(PublicNoticeGrant) or nameof(PublicNoticeItem) or nameof(CleanupBatch) or nameof(AuditEntry))) ||
            changes.Select(change => (change.Type, change.Id)).Distinct().Count() != changes.Length)
        {
            throw Conflict("The prepared notice operation has inconsistent document bindings.");
        }
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWrite, DefaultTimeout = 5 }.ToString());
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await ReportingDb.ConfigureAsync(connection, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        var batch = await ReadAsync<CleanupBatch>(connection, transaction, expectedBatch.Id, ct).ConfigureAwait(false);
        var settings = await ReadAsync<AppSettings>(connection, transaction, "settings", ct).ConfigureAwait(false) ?? new();
        var cancellation = await ReadAsync<CleanupCancellation>(connection, transaction, expectedBatch.Id, ct).ConfigureAwait(false);
        if (batch is null || batch.Status != BatchStatus.Notices || batch.NoticesStartedAt is null || batch.NoticesCompletedAt is not null || batch.DeleteAfter is not null ||
            batch.CancellationRequestedAt is not null || cancellation?.Revision == batch.Revision ||
            ModelJson.Change(batch).Json != ModelJson.Change(expectedBatch).Json)
        {
            throw Conflict("The captured plan or cancellation state changed during notice preparation.", NoticePreparationReason.PlanChanged, NoticePreparationAction.RefreshPlan);
        }
        if (ModelJson.Change(settings).Json != ModelJson.Change(expectedSettings).Json)
        {
            throw Conflict("Configuration changed during notice preparation.", NoticePreparationReason.ConfigurationChanged, NoticePreparationAction.OpenSettings);
        }
        var current = await ReportingDb.ReadAsync<ReportDelivery>(connection, transaction, """
            SELECT json FROM documents WHERE type='ReportDelivery' AND json_extract(json,'$.batchId')=$batch AND json_extract(json,'$.batchRevision')=$revision
            """, ct, ("$batch", batch.Id), ("$revision", batch.Revision)).ConfigureAwait(false);
        var expected = expectedDeliveries.ToDictionary(delivery => delivery.Id, StringComparer.Ordinal);
        if (current.Length != expected.Count || current.Any(delivery => !expected.TryGetValue(delivery.Id, out var previous) ||
            ModelJson.Change(previous).Json != ModelJson.Change(delivery).Json))
        {
            throw Conflict("Another operation prepared, claimed or changed a captured notice. Existing sending and attempt history were retained.");
        }
        var updates = changes.Where(change => change.Type == nameof(ReportDelivery)).Select(Parse<ReportDelivery>).ToArray();
        var planChanges = changes.Where(change => change.Type == nameof(CleanupBatch)).ToArray();
        if (planChanges.Length > 1 || planChanges.Any(change => change.Id != batch.Id))
        {
            throw Conflict("A prepared operation cannot replace another plan.");
        }
        var preparedBatch = planChanges.Length == 0 ? batch : Parse<CleanupBatch>(planChanges[0]);
        if (ModelJson.Change(preparedBatch with { NoticeExclusions = batch.NoticeExclusions }).Json != ModelJson.Change(batch).Json)
        {
            throw Conflict("Notice preparation cannot change the selected targets, recipient list, revision or captured waiting period.");
        }
        foreach (var delivery in updates)
        {
            if (expected.TryGetValue(delivery.Id, out var previous) && previous.Status == DeliveryStatus.ReviewRequired &&
                (delivery.Status == DeliveryStatus.ReviewRequired || delivery.Status == DeliveryStatus.Queued &&
                    (delivery.RecipientAcknowledgementId is not null || delivery.CurrentNoticeScopeCapture is not null) ||
                    delivery.Status == DeliveryStatus.Excluded && delivery.ExclusionReason == NoticeExclusionReason.CurrentFactsUnavailable) &&
                previous.RecipientAcknowledgementId is null && previous.CurrentNoticeScopeCapture is null && previous.SmtpAttemptCount == 0 && previous.SmtpAttemptedAt is null &&
                previous.SmtpClaimId is null && previous.SentAt is null && previous.SmtpCycleStartAttemptCount == 0 &&
                previous.PublicNoticeGrantId is null && previous.NoticeContentCiphertext.Length == 0 && previous.Html.Length == 0 &&
                previous.Subject.Length == 0 && previous.Recipient.Length == 0 && previous.NextAttemptAt is null)
            {
                continue;
            }
            if (expected.TryGetValue(delivery.Id, out previous) &&
                (delivery.Status != DeliveryStatus.Excluded || previous.Status is not (DeliveryStatus.Queued or DeliveryStatus.Failed) ||
                    previous.SmtpAttemptCount != 0 || previous.SmtpAttemptedAt is not null || previous.SmtpClaimId is not null || previous.SentAt is not null ||
                    (ModelJson.Change(delivery with
                    {
                        Status = previous.Status,
                        RecipientName = previous.RecipientName,
                        ExclusionReason = previous.ExclusionReason,
                        ExcludedAt = previous.ExcludedAt,
                        Error = previous.Error
                    }).Json != ModelJson.Change(previous).Json)))
            {
                throw Conflict("An existing envelope is not an untouched eligible no-send decision. It cannot be overwritten or rendered again.");
            }
        }
        var recipients = await ReportingNoticeRecipients.ReadAsync(connection, transaction, batch.NoticeRecipientIds, ct).ConfigureAwait(false);
        var inventory = await ReportingReports.InventoryAsync(connection, transaction, batch, ct, true).ConfigureAwait(false);
        if (batch.Targets.Any(target => target.Status != TargetStatus.Pending) || !NoticeRecipientReviewProof.Matches(batch, inventory))
        {
            throw Conflict("The exact frozen canonical sources, libraries or physical assets changed during rendering.", NoticePreparationReason.FrozenSelectionChanged, NoticePreparationAction.OpenCleanup);
        }
        var now = clock.GetUtcNow();
        var impacts = ReportService.SharedImpacts(batch, inventory);
        var requirements = batch.Targets.Select(target => target.LibraryIds.Concat(impacts.GetValueOrDefault(target.ItemKey) ?? [])
            .Distinct(StringComparer.Ordinal).ToArray()).ToArray();
        var approvals = await ReportingNoticeAcknowledgements.ReadAsync(connection, transaction, batch, ct).ConfigureAwait(false);
        var dispositions = NoticeRecipientSafety.Dispositions(preparedBatch, recipients.Connections, recipients.Accounts, recipients.People,
            requirements, now, approvals, current, allowCurrentCaptureCandidate: true);
        var held = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < updates.Length; index++)
        {
            var update = updates[index];
            var status = dispositions[update.PersonId];
            var person = recipients.People.SingleOrDefault(person => person.Id == update.PersonId);
            var validAutomaticNoSend = update.Status == DeliveryStatus.Excluded && update.ExclusionReason == NoticeExclusionReason.CurrentFactsUnavailable &&
                status.Disposition is "heldReview" or "heldBlocked" &&
                preparedBatch.NoticeExclusions.SingleOrDefault(entry => entry.DeliveryId == update.Id) is { } noSendEntry &&
                noSendEntry.ReasonCode == status.Reason &&
                NoticeRecipientNoSendProof.ValidLedger(preparedBatch, noSendEntry, NoticeRecipientAcknowledgementBinding.Scope(batch, [])) &&
                NoticeRecipientNoSendProof.MatchesDelivery(preparedBatch, noSendEntry, update);
            // An untouched queued envelope is classified as existing. Validate the proposed
            // exclusion against current facts independently of that presentation status.
            var exclusionFacts = update.Status == DeliveryStatus.Excluded && expected.ContainsKey(update.Id)
                ? NoticeRecipientDisposition.Classify(batch, update.PersonId, person, status.SystemIdentity, false, null, requirements, now)
                : status;
            var validOrdinaryExclusion = update.Status == DeliveryStatus.Excluded && exclusionFacts.Disposition == "excludable" &&
                (update.ExclusionReason == NoticeExclusionReason.MissingEmail && exclusionFacts.Reason == "missingEmail" ||
                    update.ExclusionReason == NoticeExclusionReason.SystemIdentity && exclusionFacts.SystemIdentity);
            var invalid = update.Status == DeliveryStatus.Queued && (status.Disposition != "eligible" || person is null ||
                !PersonEmail.SameMailbox(person.Email, update.Recipient) ||
                !NoticeTokens.Equal(update.NoticePreferenceFingerprint, NoticeTokens.Preferences(person)) ||
                status.ReviewAcknowledged && (update.RecipientAcknowledgementId != approvals.Items.Single(approval => approval.PersonId == person.Id).Id ||
                    update.RecipientAcknowledgementScope != NoticeRecipientAcknowledgementBinding.Scope(batch, requirements))) ||
                update.Status == DeliveryStatus.Excluded && !validOrdinaryExclusion && !validAutomaticNoSend;
            if (invalid)
            {
                if (expected.TryGetValue(update.Id, out var original) && original.Status != DeliveryStatus.ReviewRequired)
                {
                    throw Conflict("Recipient details changed during preparation. The original envelope and its history were retained.");
                }
                if (status.Reason == "eligible")
                {
                    status = status with
                    {
                        Disposition = "heldReview",
                        Reason = person is not null && !PersonEmail.SameMailbox(person.Email, update.Recipient)
                        ? "emailMismatch" : "preferencesChanged",
                        RequiresReview = true
                    };
                }
                updates[index] = NoticePreparationHolds.Create(batch, update.PersonId, status, now, update);
                held.Add(update.PersonId);
            }
        }
        var protectedRecipients = updates.Where(delivery => delivery.Status == DeliveryStatus.Queued &&
                (delivery.RecipientAcknowledgementId is not null || delivery.CurrentNoticeScopeCapture is not null) ||
            delivery.Status == DeliveryStatus.Excluded && delivery.ExclusionReason == NoticeExclusionReason.CurrentFactsUnavailable)
            .Select(delivery => delivery.PersonId).ToArray();
        if (protectedRecipients.Length > 0)
        {
            var historical = await ReportingNoticeRecipientHistory.ReadAsync(connection, transaction, batch.Id, protectedRecipients, ct).ConfigureAwait(false);
            if (historical.Count > 0)
            {
                throw NoticePreparationErrors.Create("A reviewed recipient acquired SMTP claim, attempt or private-link history before queue commit. Refresh deliveries; no new message or capability was written.",
                    new(NoticePreparationKind.PreparationConflict, NoticePreparationReason.HistoryPresent,
                        historical.Order(StringComparer.Ordinal).First(), NoticePreparationAction.ReviewDeliveries));
            }
        }
        preparedBatch = preparedBatch with { NoticeExclusions = preparedBatch.NoticeExclusions.Where(entry => !held.Contains(entry.PersonId)).ToArray() };
        var liveGrants = updates.Where(delivery => delivery.Status == DeliveryStatus.Queued && delivery.PublicNoticeGrantId is not null)
            .Select(delivery => delivery.PublicNoticeGrantId!).ToHashSet(StringComparer.Ordinal);
        var grants = changes.Where(change => change.Type == nameof(PublicNoticeGrant)).Select(Parse<PublicNoticeGrant>)
            .Where(grant => liveGrants.Contains(grant.Id)).ToArray();
        var items = changes.Where(change => change.Type == nameof(PublicNoticeItem)).Select(Parse<PublicNoticeItem>)
            .Where(item => liveGrants.Contains(item.GrantId)).ToArray();
        var complete = current.Where(delivery => updates.All(update => update.Id != delivery.Id)).Concat(updates).ToArray();
        var recipientMap = recipients.People.ToDictionary(person => person.Id, StringComparer.Ordinal);
        var approvalByPerson = approvals.Items.ToDictionary(approval => approval.PersonId, StringComparer.Ordinal);
        var revokedIds = approvals.RevokedIds.ToHashSet(StringComparer.Ordinal);
        var scopeHash = NoticeRecipientAcknowledgementBinding.Scope(batch, requirements);
        var selectionHash = NoticeRecipientAcknowledgementBinding.Scope(batch, []);
        var completedStatuses = complete.Select(delivery =>
            NoticeRecipientDisposition.Classify(preparedBatch, delivery.PersonId, recipientMap.GetValueOrDefault(delivery.PersonId),
                dispositions[delivery.PersonId].SystemIdentity, false, delivery, requirements, now, approvalByPerson.GetValueOrDefault(delivery.PersonId),
                revokedIds.Contains(NoticeRecipientAcknowledgementBinding.Id(batch, delivery.PersonId)), scopeHash, selectionHash)).ToArray();
        var existingNeedsReview = completedStatuses.Count(status => status.DeliveryStatus != DeliveryStatus.ReviewRequired && status.RequiresReview);
        var result = new NoticeQueueResult(updates.Count(delivery => delivery.Status == DeliveryStatus.Queued),
            complete.Count(delivery => delivery.Status == DeliveryStatus.Excluded && delivery.ExclusionReason == NoticeExclusionReason.SystemIdentity),
            complete.Count(delivery => delivery.Status == DeliveryStatus.Excluded && delivery.ExclusionReason == NoticeExclusionReason.MissingEmail),
            current.Count(delivery => delivery.Status is not (DeliveryStatus.ReviewRequired or DeliveryStatus.Excluded)),
            existingNeedsReview > 0 || complete.Any(delivery => delivery.Status == DeliveryStatus.ReviewRequired) || complete.All(delivery => delivery.Status == DeliveryStatus.Excluded))
        {
            ExistingNeedsReview = existingNeedsReview,
            ExcludedNoSend = complete.Count(delivery => delivery.Status == DeliveryStatus.Excluded && delivery.ExclusionReason == NoticeExclusionReason.AdministratorDecision),
            NotNotified = complete.Count(delivery => delivery.Status == DeliveryStatus.Excluded && delivery.ExclusionReason == NoticeExclusionReason.CurrentFactsUnavailable),
            HeldReview = completedStatuses.Count(status => status.Disposition == "heldReview"),
            HeldBlocked = completedStatuses.Count(status => status.Disposition == "heldBlocked")
        };
        var updatedDocuments = updates.Where(delivery => !expected.TryGetValue(delivery.Id, out var previous) ||
            ModelJson.Change(delivery).Json != ModelJson.Change(previous).Json).Select(ModelJson.Change).ToArray();
        var retainedAudits = changes.Where(change => change.Type == nameof(AuditEntry)).Select(Parse<AuditEntry>)
            .Where(audit => audit.Action != "reports.queued" && (!HeldAuditPerson(audit, out var personId) || !held.Contains(personId))).Select(ModelJson.Change);
        var queueAudit = changes.Where(change => change.Type == nameof(AuditEntry)).Select(Parse<AuditEntry>).SingleOrDefault(audit => audit.Action == "reports.queued");
        changes = updatedDocuments.Concat(grants.Select(ModelJson.Change)).Concat(items.Select(ModelJson.Change)).Concat(retainedAudits).ToArray();
        if (ModelJson.Change(preparedBatch).Json != ModelJson.Change(batch).Json)
        {
            changes = [.. changes, ModelJson.Change(preparedBatch)];
        }
        if (changes.Length == 0)
        {
            return result;
        }
        foreach (var heldDelivery in updatedDocuments.Select(Parse<ReportDelivery>).Where(delivery => delivery.Status == DeliveryStatus.ReviewRequired))
        {
            changes = [.. changes, ModelJson.Change(new AuditEntry
            {
                Id = Guid.NewGuid().ToString("N"),
                At = now,
                Actor = queueAudit?.Actor ?? "administrator",
                Action = "notice.recipient.held",
                Detail = JsonSerializer.Serialize(new
                {
                    BatchId = batch.Id,
                    batch.Revision,
                    heldDelivery.PersonId,
                    DeliveryId = heldDelivery.Id,
                    Name = heldDelivery.RecipientName,
                    Reason = heldDelivery.PreparationReason,
                    ReviewRequired = heldDelivery.PreparationReviewRequired,
                    SmtpAttempts = 0,
                    HasMessage = false,
                    HasCapability = false
                }, ModelJson.Options)
            })];
        }
        if (queueAudit is not null)
        {
            queueAudit.Detail = JsonSerializer.Serialize(new
            {
                BatchId = batch.Id,
                batch.Revision,
                result.Queued,
                result.ExcludedSystem,
                result.ExcludedMissingEmail,
                result.ExcludedNoSend,
                result.NotNotified,
                result.AlreadyPrepared,
                result.ReviewRequired,
                result.HeldReview,
                result.HeldBlocked,
                result.ExistingNeedsReview
            }, ModelJson.Options);
            changes = [.. changes, ModelJson.Change(queueAudit)];
        }
        var people = NoticeRecipientSafety.ValidatePreparedQueue(preparedBatch, updates, complete, recipients.Connections, recipients.Accounts,
            recipients.People, requirements, now, approvals.Items, approvals.RevokedIds);
        ValidateCapabilities(batch, updates, grants, items, people, inventory, now);
        if (updates.Any(delivery => delivery.Status == DeliveryStatus.Queued) && string.IsNullOrWhiteSpace(settings.Smtp.Host))
        {
            throw Conflict("SMTP is no longer configured.");
        }
        await VerifyExclusionHistoryAsync(connection, transaction, preparedBatch, recipients.People, ct).ConfigureAwait(false);
        var projection = new ReportingChanges();
        try
        {
            foreach (var change in changes)
            {
                var before = change.Type == nameof(CleanupBatch) ? ModelJson.Change(batch).Json :
                    change.Type == nameof(ReportDelivery) && expected.TryGetValue(change.Id, out var previous) ? ModelJson.Change(previous).Json : null;
                projection.Add(change, before);
                await SqliteReportingStore.WriteDocumentAsync(connection, transaction, change, ct, insertOnly: before is null).ConfigureAwait(false);
            }
            await new ReportingProjection(connection, transaction).ApplyAsync(projection, ct).ConfigureAwait(false);
            var finalNow = clock.GetUtcNow();
            NoticeRecipientSafety.ValidatePreparedQueue(preparedBatch, updates, complete, recipients.Connections, recipients.Accounts,
                recipients.People, requirements, finalNow, approvals.Items, approvals.RevokedIds);
            ValidateCapabilities(batch, updates, grants, items, people, inventory, finalNow);
            ct.ThrowIfCancellationRequested();
            transaction.Commit();
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
        {
            throw new ReportingException("A prepared notice or capability conflicted with existing durable history. Refresh the plan; nothing was changed.", 409, exception);
        }
        signal?.Committed(changes.Select(change => change.Type));
        return result;
    }

    private static bool HeldAuditPerson(AuditEntry audit, out string personId)
    {
        personId = "";
        if (audit.Action != "notice.recipient.excluded")
        {
            return false;
        }
        using var detail = JsonDocument.Parse(audit.Detail);
        personId = detail.RootElement.GetProperty("personId").GetString() ?? "";
        return true;
    }

    private static void ValidateCapabilities(CleanupBatch batch, ReportDelivery[] updates, PublicNoticeGrant[] grants, PublicNoticeItem[] items,
        IReadOnlyDictionary<string, Person> people, LibrarySnapshot inventory, DateTimeOffset now)
    {
        var targets = batch.Targets.ToDictionary(target => target.ItemKey, StringComparer.Ordinal);
        var impacts = ReportService.SharedImpacts(batch, inventory);
        var byGrant = items.ToLookup(item => item.GrantId, StringComparer.Ordinal);
        if (items.Any(item => grants.All(grant => grant.Id != item.GrantId)) || grants.Select(grant => grant.PersonId).Distinct(StringComparer.Ordinal).Count() != grants.Length)
        {
            throw Conflict("Prepared private items have an unbound recipient or grant.");
        }
        foreach (var grant in grants)
        {
            var delivery = updates.SingleOrDefault(delivery => delivery.PublicNoticeGrantId == grant.Id && delivery.Status == DeliveryStatus.Queued);
            var frozen = byGrant[grant.Id].OrderBy(item => item.Position).ToArray();
            if (delivery is null || !people.TryGetValue(delivery.PersonId, out var person) || grant.PersonId != delivery.PersonId ||
                grant.RecipientAcknowledgementId != delivery.RecipientAcknowledgementId || grant.RecipientAcknowledgementScope != delivery.RecipientAcknowledgementScope ||
                grant.BatchId != batch.Id || grant.Revision != batch.Revision || grant.NoticesStartedAt != batch.NoticesStartedAt || grant.NoticeDays != batch.NoticeDays ||
                !NoticeTokens.Equal(grant.PreferenceFingerprint, NoticeTokens.Preferences(person)) ||
                grant.TotalItems != frozen.Length || frozen.Length == 0 || frozen.Length > batch.Targets.Count ||
                frozen.Select(item => item.Item.ItemKey).Distinct(StringComparer.Ordinal).Count() != frozen.Length ||
                grant.KeepProofHash.Length != 64 || grant.KeepItemProofs.Length != frozen.Length ||
                grant.CurrentNoticeScopeCapture is not null &&
                    (!CurrentNoticeScopeCaptureBinding.Same(grant.CurrentNoticeScopeCapture, delivery.CurrentNoticeScopeCapture) || grant.RecipientAcknowledgementId is not null ||
                        !CurrentNoticeScopeCaptureBinding.Valid(grant.CurrentNoticeScopeCapture, batch, person, now)) ||
                !RequirementsEqual(grant.LibraryAccessRequirements, frozen.Select(item => item.Item.AuthorizedLibraryIds)) ||
                !RequirementsEqual(delivery.LibraryAccessRequirements, frozen.Select(item => item.Item.AuthorizedLibraryIds)) ||
                !LibraryAccessRules.RequirementsAvailable(person, grant.LibraryAccessRequirements, now))
            {
                throw Conflict("A prepared private capability no longer matches its exact captured recipient and notice generation.");
            }
            for (var position = 0; position < frozen.Length; position++)
            {
                var item = frozen[position];
                if (item.Position != position || item.Id != grant.Id + ":" + position.ToString("D10", CultureInfo.InvariantCulture) ||
                    !NoticeTokens.Equal(grant.KeepItemProofs[position], NoticeTokens.KeepItemHash(item)) ||
                    !targets.TryGetValue(item.Item.ItemKey, out var target) || !NoticeRecipientReviewProof.MatchesIssued(target, item.Target))
                {
                    throw Conflict("A prepared private item does not match an original frozen selection.");
                }
                var allowed = target.LibraryIds.Concat(impacts.GetValueOrDefault(target.ItemKey) ?? []).ToHashSet(StringComparer.Ordinal);
                if (item.Item.AuthorizedLibraryIds.Length == 0 || item.Item.AuthorizedLibraryIds.Any(library => !allowed.Contains(library) || !LibraryAccessRules.Allows(person, library, now)))
                {
                    throw Conflict("A prepared notice library is no longer authorized by the exact selected or proven impacted physical assets.");
                }
            }
        }
        if (updates.Where(delivery => delivery.Status == DeliveryStatus.Queued && delivery.PublicNoticeGrantId is not null)
            .Any(delivery => grants.All(grant => grant.Id != delivery.PublicNoticeGrantId)))
        {
            throw Conflict("A new envelope is missing its newly prepared purpose-bound capability.");
        }
    }

    private static bool RequirementsEqual(string[][] captured, IEnumerable<string[]> items)
    {
        static string[] Normalize(IEnumerable<string[]> requirements) => requirements
            .Select(ids => JsonSerializer.Serialize(ids.Order(StringComparer.Ordinal))).Order(StringComparer.Ordinal).ToArray();
        return Normalize(captured).SequenceEqual(Normalize(items));
    }

    private static async Task VerifyExclusionHistoryAsync(SqliteConnection connection, SqliteTransaction transaction, CleanupBatch batch, Person[] people, CancellationToken ct)
    {
        if (batch.NoticeExclusions.Length == 0)
        {
            return;
        }
        var map = people.ToDictionary(person => person.Id, StringComparer.Ordinal);
        var excluded = batch.NoticeExclusions.Select(exclusion => exclusion.PersonId).ToHashSet(StringComparer.Ordinal);
        var aliases = people.Where(person => excluded.Contains(Identity.PersonId(person.Id, map))).Select(person => person.Id).ToArray();
        var history = await ReportingDb.ReadAsync<ReportDelivery>(connection, transaction, """
            SELECT json FROM documents WHERE type='ReportDelivery' AND json_extract(json,'$.batchId')=$batch
                AND json_extract(json,'$.personId') IN (SELECT value FROM json_each($people))
            """, ct, ("$batch", batch.Id), ("$people", JsonSerializer.Serialize(aliases))).ConfigureAwait(false);
        if (history.Any(delivery => delivery.Status is DeliveryStatus.Accepted or DeliveryStatus.Sending or DeliveryStatus.Uncertain ||
            delivery.SmtpAttemptCount != 0 || delivery.SmtpAttemptedAt is not null || delivery.SmtpClaimId is not null || delivery.SentAt is not null))
        {
            throw Conflict("A proposed excluded recipient has durable prior attempt or acceptance evidence. Review delivery history instead of changing that obligation.");
        }
        await using var command = ReportingDb.Command(connection, transaction, """
            SELECT EXISTS(SELECT 1 FROM documents WHERE type='AuditEntry' AND json_extract(json,'$.action')='notice.smtp.claimed'
                AND json_extract(json_extract(json,'$.detail'),'$.deliveryId') IN (SELECT value FROM json_each($ids)))
            """, ("$ids", JsonSerializer.Serialize(history.Select(delivery => delivery.Id).Concat(batch.NoticeExclusions.Select(exclusion => exclusion.DeliveryId)).Distinct(StringComparer.Ordinal))));
        if (Convert.ToBoolean(await command.ExecuteScalarAsync(ct).ConfigureAwait(false)))
        {
            throw Conflict("An excluded recipient has a durable SMTP claim audit even though its current row appears untouched. Review delivery history; no exclusion was applied.");
        }
    }

    private static T Parse<T>(StoredChange change) where T : Entity => JsonSerializer.Deserialize<T>(change.Json!, ModelJson.Options)
        ?? throw Conflict("A prepared notice document is unavailable.");

    private static async Task<T?> ReadAsync<T>(SqliteConnection connection, SqliteTransaction transaction, string id, CancellationToken ct) where T : Entity =>
        (await ReportingDb.ReadAsync<T>(connection, transaction, "SELECT json FROM documents WHERE type=$type AND id=$id", ct,
            ("$type", typeof(T).Name), ("$id", id)).ConfigureAwait(false)).SingleOrDefault();

    private static ReportingException Conflict(string message, NoticePreparationReason reason = NoticePreparationReason.DeliveryChanged,
        NoticePreparationAction action = NoticePreparationAction.ReviewDeliveries) => NoticePreparationErrors.Create(
            message + " Refresh the captured plan and current delivery history before trying again; nothing was queued.",
            new(NoticePreparationKind.PreparationConflict, reason, null, action));
}
