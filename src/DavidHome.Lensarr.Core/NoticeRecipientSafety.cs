using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Preserves captured obligations except explicit audited no-send decisions for never-attempted recipients.</summary>
public static class NoticeRecipientSafety
{
    /// <summary>Revalidates a prepared queue against current scoped canonical facts; never changes recipients or delivery obligations.</summary>
    public static IReadOnlyDictionary<string, Person> ValidatePreparedQueue(CleanupBatch batch, ReportDelivery[] prepared, ReportDelivery[] complete,
        Connection[] connections, ExternalUser[] accounts, Person[] profiles, string[][] requirements, DateTimeOffset now,
        NoticeRecipientAcknowledgement[]? acknowledgements = null, string[]? revokedAcknowledgementIds = null)
    {
        var evidence = Classify(connections, accounts, profiles);
        var frozenSelectionHash = NoticeRecipientAcknowledgementBinding.Scope(batch, []);
        if (complete.Any(delivery => delivery.BatchId != batch.Id || delivery.BatchRevision != batch.Revision ||
                !batch.NoticeRecipientIds.Contains(delivery.PersonId)) || complete.GroupBy(delivery => delivery.PersonId).Any(group => group.Count() != 1))
        {
            throw new ReportingException("Existing notice records do not match the exact captured recipients. Review delivery history; nothing was changed.", 409);
        }
        foreach (var exclusion in batch.NoticeExclusions.Where(exclusion => prepared.Any(delivery => delivery.Id == exclusion.DeliveryId)))
        {
            var delivery = complete.SingleOrDefault(delivery => delivery.Id == exclusion.DeliveryId);
            if (!ReviewedExclusion(batch, exclusion.PersonId, evidence, frozenSelectionHash) || delivery is null || delivery.Status != DeliveryStatus.Excluded ||
                delivery.ExclusionReason != exclusion.Reason || delivery.ExcludedAt != exclusion.At ||
                delivery.SmtpAttemptCount != 0 || delivery.SmtpAttemptedAt is not null || delivery.SmtpClaimId is not null || delivery.SentAt is not null)
            {
                throw new ReportingException("A no-send decision lacks current proven identity, address or never-attempted evidence. Review recipients; nothing was changed.", 409);
            }
        }
        foreach (var delivery in prepared)
        {
            if (delivery.Id != Identity.For(batch.Id, batch.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture), delivery.PersonId) ||
                delivery.BatchId != batch.Id || delivery.BatchRevision != batch.Revision || !batch.NoticeRecipientIds.Contains(delivery.PersonId) ||
                delivery.Status is not (DeliveryStatus.Queued or DeliveryStatus.Excluded or DeliveryStatus.ReviewRequired) || delivery.SmtpAttemptCount != 0 ||
                delivery.SmtpAttemptedAt is not null || delivery.SmtpClaimId is not null || delivery.SentAt is not null)
            {
                throw new ReportingException("A prepared notice no longer has an untouched captured recipient binding. Refresh delivery history; nothing was queued.", 409);
            }
            if (delivery.Status == DeliveryStatus.ReviewRequired)
            {
                if (delivery.PublicNoticeGrantId is not null || delivery.NoticeContentCiphertext.Length > 0 || delivery.Html.Length > 0 ||
                    delivery.Subject.Length > 0 || delivery.Recipient.Length > 0 || delivery.NextAttemptAt is not null || delivery.PreparationReason is null)
                {
                    throw new ReportingException("A held recipient cannot contain a message, capability or scheduled SMTP work.", 409);
                }
                continue;
            }
            if (delivery.Status == DeliveryStatus.Excluded)
            {
                if (!batch.NoticeExclusions.Any(exclusion => exclusion.DeliveryId == delivery.Id))
                {
                    throw new ReportingException("An exclusion is missing its explicit reviewed ledger. Nothing was queued.", 409);
                }
                var entry = batch.NoticeExclusions.Single(exclusion => exclusion.DeliveryId == delivery.Id);
                if (entry.Reason is NoticeExclusionReason.AdministratorDecision or NoticeExclusionReason.CurrentFactsUnavailable &&
                    (!NoticeRecipientNoSendProof.ValidLedger(batch, entry, frozenSelectionHash) || !NoticeRecipientNoSendProof.MatchesDelivery(batch, entry, delivery)))
                {
                    throw new ReportingException("A not-notified record lacks its exact body-free, never-attempted proof.", 409);
                }
                continue;
            }
            var acknowledgement = acknowledgements?.SingleOrDefault(approval => approval.Id == delivery.RecipientAcknowledgementId);
            var approved = delivery.RecipientAcknowledgementId is not null && evidence.People.TryGetValue(delivery.PersonId, out var approvedPerson) &&
                NoticeRecipientAcknowledgementBinding.Valid(acknowledgement, revokedAcknowledgementIds?.Contains(delivery.RecipientAcknowledgementId) != false,
                    batch, approvedPerson, delivery.RecipientAcknowledgementScope ?? "", now, frozenSelectionHash);
            var currentCapture = delivery.RecipientAcknowledgementId is null && evidence.People.TryGetValue(delivery.PersonId, out var capturedPerson) &&
                CurrentNoticeScopeCaptureBinding.Valid(delivery.CurrentNoticeScopeCapture, batch, capturedPerson, requirements, now);
            if (delivery.RecipientAcknowledgementId is not null && !approved ||
                !approved && !currentCapture && RequiresReview(batch, delivery.PersonId, evidence) ||
                !currentCapture && TemporarilyUnavailable(delivery.PersonId, evidence, now, batch))
            {
                throw new ReportingException("The prepared recipient requires current review or fresh permission verification.", 409);
            }
            if (!evidence.People.TryGetValue(delivery.PersonId, out var person) || person.MergedIntoId is not null || person.IsSystemIdentity ||
                !person.ReportEnabled || !person.LibraryAccessConfirmed)
            {
                throw new ReportingException($"Captured recipient {delivery.PersonId} is no longer eligible: current identity, report preference or verified library access does not permit this notice. Review the current profile; nothing was queued.", 409);
            }
            if (!PersonEmail.SameMailbox(person.Email, delivery.Recipient))
            {
                throw new ReportingException($"Captured recipient {delivery.PersonId} has a different or unusable email compared with the prepared notice (emailMismatch). Check current contact details before retrying; nothing was queued.", 409);
            }
            if (delivery.NoticeContentCiphertext.Length == 0)
            {
                throw new ReportingException($"Captured recipient {delivery.PersonId} has no protected prepared message (messageUnavailable). Review notice preparation; nothing was queued.", 409);
            }
            if (!NoticeTokens.Equal(delivery.NoticePreferenceFingerprint, NoticeTokens.Preferences(person)))
            {
                throw new ReportingException($"Captured recipient {delivery.PersonId} has changed privacy preferences compared with the prepared notice (preferencesChanged). Review current recipient facts; nothing was queued.", 409);
            }
            if (!LibraryAccessRules.RequirementsAvailable(person, delivery.LibraryAccessRequirements, now))
            {
                throw new ReportingException($"Captured recipient {delivery.PersonId} cannot currently access every prepared notice scope (permissionsUnavailable). Check permission verification and freshness; nothing was queued.", 409);
            }
        }
        return evidence.People;
    }

    /// <summary>Verifies current captured obligations for a readiness claim inside the caller's coherent snapshot.</summary>
    public static bool ReadinessAllowed(CleanupBatch batch, Connection[] connections, ExternalUser[] accounts, Person[] people, DateTimeOffset now)
    {
        var evidence = Classify(connections, accounts, people);
        return !RequiresReview(batch, evidence) && !batch.NoticeRecipientIds.Any(id => TemporarilyUnavailable(id, evidence, now, batch));
    }

    /// <summary>Classifies only captured canonical facts against shared exact frozen scope alternatives.</summary>
    public static IReadOnlyDictionary<string, NoticeRecipientStatus> Dispositions(CleanupBatch batch, Connection[] connections,
        ExternalUser[] accounts, Person[] profiles, string[][] requirements, DateTimeOffset now,
        NoticeRecipientAcknowledgements? acknowledgements = null, ReportDelivery[]? deliveries = null, bool allowCurrentCaptureCandidate = false)
    {
        var evidence = Classify(connections, accounts, profiles);
        var scopeHash = NoticeRecipientAcknowledgementBinding.Scope(batch, requirements);
        var selectionHash = NoticeRecipientAcknowledgementBinding.Scope(batch, []);
        var deliveryByPerson = (deliveries ?? []).ToDictionary(delivery => delivery.PersonId, StringComparer.Ordinal);
        return batch.NoticeRecipientIds.Distinct(StringComparer.Ordinal).ToDictionary(id => id,
            id => NoticeRecipientDisposition.Classify(batch, id, evidence.People.GetValueOrDefault(id),
                evidence.ProvenSystemPeople.Contains(id), false, deliveryByPerson.GetValueOrDefault(id), requirements, now,
                acknowledgements?.Items.SingleOrDefault(approval => approval.PersonId == id),
                acknowledgements?.RevokedIds.Contains(NoticeRecipientAcknowledgementBinding.Id(batch, id)) != false, scopeHash, selectionHash,
                allowCurrentCaptureCandidate: allowCurrentCaptureCandidate), StringComparer.Ordinal);
    }

    internal static async Task<NoticeRecipientAcknowledgements> AcknowledgementsAsync(IReportingStore store, CleanupBatch batch, CancellationToken ct)
    {
        var approvals = new List<NoticeRecipientAcknowledgement>();
        var revoked = new List<string>();
        foreach (var ids in batch.NoticeRecipientIds.Select(id => NoticeRecipientAcknowledgementBinding.Id(batch, id)).Distinct(StringComparer.Ordinal).Chunk(4000))
        {
            approvals.AddRange(await store.ReadManyAsync<NoticeRecipientAcknowledgement>(ids, ct).ConfigureAwait(false));
            revoked.AddRange((await store.ReadManyAsync<NoticeRecipientAcknowledgementRevocation>(ids, ct).ConfigureAwait(false)).Select(row => row.Id));
        }
        return new(approvals.ToArray(), revoked.ToArray());
    }

    internal static bool AcknowledgedDelivery(CleanupBatch batch, Person person, ReportDelivery? delivery,
        NoticeRecipientAcknowledgements approvals, DateTimeOffset now) => delivery is not null && delivery.RecipientAcknowledgementId is { } id &&
        delivery.PersonId == person.Id && delivery.BatchId == batch.Id && delivery.BatchRevision == batch.Revision &&
        delivery.PublicNoticeGrantId is not null && delivery.NoticeContentCiphertext.Length > 0 &&
        NoticeTokens.Equal(delivery.NoticePreferenceFingerprint, NoticeTokens.Preferences(person)) &&
        LibraryAccessRules.RequirementsAvailable(person, delivery.LibraryAccessRequirements, now) &&
        NoticeRecipientAcknowledgementBinding.Valid(approvals.Items.SingleOrDefault(approval => approval.Id == id), approvals.RevokedIds.Contains(id),
            batch, person, delivery.RecipientAcknowledgementScope ?? "", now);

    internal static async Task<bool> CurrentReadinessAsync(IReportingStore store, CleanupBatch batch, NoticeRecipientEvidence evidence,
        DateTimeOffset now, CancellationToken ct)
    {
        var deliveries = new List<ReportDelivery>();
        foreach (var ids in batch.NoticeRecipientIds.Select(id => Identity.For(batch.Id,
            batch.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture), id)).Distinct(StringComparer.Ordinal).Chunk(4000))
        {
            deliveries.AddRange(await store.ReadManyAsync<ReportDelivery>(ids, ct).ConfigureAwait(false));
        }
        var approvals = deliveries.Any(delivery => delivery.RecipientAcknowledgementId is not null)
            ? await AcknowledgementsAsync(store, batch, ct).ConfigureAwait(false) : new NoticeRecipientAcknowledgements([], []);
        var captureIds = deliveries.Where(delivery => delivery.CurrentNoticeScopeCapture is not null)
            .Select(delivery => CurrentNoticeScopeCaptureBinding.RevocationId(delivery.CurrentNoticeScopeCapture!)).Distinct(StringComparer.Ordinal).ToArray();
        var revocations = captureIds.Length == 0 ? [] : await store.ReadManyAsync<CurrentNoticeScopeCaptureRevocation>(captureIds, ct).ConfigureAwait(false);
        return ReadinessWithBindings(batch, evidence, deliveries.ToArray(), approvals, now,
            revocations.Select(revocation => revocation.Id).ToHashSet(StringComparer.Ordinal));
    }

    /// <summary>Verifies explicit accepted approval references without upgrading any old null-reference obligation.</summary>
    public static bool ReadinessWithBindings(CleanupBatch batch, Connection[] connections, ExternalUser[] accounts, Person[] profiles,
        ReportDelivery[] deliveries, NoticeRecipientAcknowledgements acknowledgements, DateTimeOffset now) =>
        ReadinessWithBindings(batch, Classify(connections, accounts, profiles), deliveries, acknowledgements, now);

    private static bool ReadinessWithBindings(CleanupBatch batch, NoticeRecipientEvidence evidence, ReportDelivery[] deliveries,
        NoticeRecipientAcknowledgements acknowledgements, DateTimeOffset now, IReadOnlySet<string>? currentCaptureRevocations = null)
    {
        var selectionHash = NoticeRecipientAcknowledgementBinding.Scope(batch, []);
        foreach (var id in batch.NoticeRecipientIds)
        {
            var delivery = deliveries.SingleOrDefault(delivery => delivery.PersonId == id && delivery.BatchId == batch.Id && delivery.BatchRevision == batch.Revision);
            if (batch.NoticeExclusions.Any(exclusion => exclusion.PersonId == id) && ReviewedExclusion(batch, id, evidence, selectionHash))
            {
                var exclusion = batch.NoticeExclusions.Single(exclusion => exclusion.PersonId == id);
                if (delivery is null || delivery.Status != DeliveryStatus.Excluded || delivery.ExclusionReason != exclusion.Reason ||
                    delivery.ExcludedAt != exclusion.At || delivery.SmtpAttemptCount != 0 || delivery.SmtpAttemptedAt is not null ||
                    delivery.SmtpClaimId is not null || delivery.SentAt is not null)
                {
                    return false;
                }
                if (exclusion.Reason is NoticeExclusionReason.AdministratorDecision or NoticeExclusionReason.CurrentFactsUnavailable &&
                    !NoticeRecipientNoSendProof.MatchesDelivery(batch, exclusion, delivery))
                {
                    return false;
                }
                continue;
            }
            if (!evidence.People.TryGetValue(id, out var currentPerson) || currentPerson.MergedIntoId is not null || currentPerson.IsSystemIdentity)
            {
                return false;
            }
            if (delivery?.RecipientAcknowledgementId is not null)
            {
                if (delivery.Status != DeliveryStatus.Accepted || !evidence.People.TryGetValue(id, out var person) ||
                    !AcknowledgedDelivery(batch, person, delivery, acknowledgements, now))
                {
                    return false;
                }
                continue;
            }
            if (delivery?.CurrentNoticeScopeCapture is not null &&
                currentCaptureRevocations?.Contains(CurrentNoticeScopeCaptureBinding.RevocationId(delivery.CurrentNoticeScopeCapture)) != true &&
                CurrentNoticeScopeCaptureBinding.Valid(delivery.CurrentNoticeScopeCapture, batch, currentPerson, now) &&
                LibraryAccessRules.RequirementsAvailable(currentPerson, delivery.LibraryAccessRequirements, now))
            {
                continue;
            }
            var currentCapture = delivery?.RecipientAcknowledgementId is null &&
                delivery?.CurrentNoticeScopeCapture is { } capture &&
                currentCaptureRevocations?.Contains(CurrentNoticeScopeCaptureBinding.RevocationId(capture)) != true &&
                CurrentNoticeScopeCaptureBinding.Valid(delivery?.CurrentNoticeScopeCapture, batch, currentPerson, now) &&
                LibraryAccessRules.RequirementsAvailable(currentPerson, delivery?.LibraryAccessRequirements ?? [], now);
            if (!currentCapture && (RequiresReview(batch, id, evidence) || TemporarilyUnavailable(id, evidence, now, batch)))
            {
                return false;
            }
        }
        return !batch.NoticeExclusions.Any(exclusion => !batch.NoticeRecipientIds.Contains(exclusion.PersonId));
    }

    internal static async Task<NoticeRecipientEvidence> PeopleAsync(IReportingStore store, CancellationToken ct)
    {
        var people = await store.ReadAllAsync<Person>(ct).ConfigureAwait(false);
        var accounts = await store.ReadAllAsync<ExternalUser>(ct).ConfigureAwait(false);
        var connections = await store.ReadAllAsync<Connection>(ct).ConfigureAwait(false);
        return Classify(connections, accounts, people);
    }

    internal static NoticeRecipientEvidence Classify(Connection[] connections, ExternalUser[] accounts, Person[] profiles)
    {
        var people = SystemIdentityProfiles.Classify(connections, accounts, profiles);
        var providers = connections.ToDictionary(connection => connection.Id);
        var proven = new HashSet<string>(StringComparer.Ordinal);
        foreach (var account in accounts.Where(account => SystemIdentityProfiles.IsKnown(account, providers)))
        {
            var origin = account.SystemProfileId;
            if (string.IsNullOrWhiteSpace(origin))
            {
                origin = account.PersonId;
            }
            if (string.IsNullOrWhiteSpace(origin))
            {
                origin = Identity.For("person", account.Id);
            }
            var canonical = Identity.PersonId(origin, people);
            if (people.TryGetValue(canonical, out var person) && person.IsSystemIdentity)
            {
                proven.Add(canonical);
            }
        }
        return new(people, proven);
    }

    internal static bool RequiresReview(CleanupBatch batch, NoticeRecipientEvidence evidence) =>
        batch.NoticeExclusions.Any(exclusion => !batch.NoticeRecipientIds.Contains(exclusion.PersonId)) ||
        batch.NoticeRecipientIds.Any(id => RequiresReview(batch, id, evidence));

    internal static NoticeExclusionReason ExclusionReason(string id, NoticeRecipientEvidence evidence)
    {
        var people = evidence.People;
        if (!people.TryGetValue(id, out var person) || person.MergedIntoId is not null || Identity.PersonId(id, people) != id)
        {
            return NoticeExclusionReason.None;
        }
        if (person.IsSystemIdentity)
        {
            return evidence.ProvenSystemPeople.Contains(id) ? NoticeExclusionReason.SystemIdentity : NoticeExclusionReason.None;
        }
        return person.ReportEnabled && person.LibraryAccessConfirmed && PersonEmail.Normalize(person.Email) is null ? NoticeExclusionReason.MissingEmail : NoticeExclusionReason.None;
    }

    private static bool ReviewedExclusion(CleanupBatch batch, string id, NoticeRecipientEvidence evidence, string? selectionHash = null)
    {
        var exclusions = batch.NoticeExclusions.Where(exclusion => exclusion.PersonId == id).ToArray();
        if (exclusions.Length == 1 && exclusions[0].Reason is NoticeExclusionReason.AdministratorDecision or NoticeExclusionReason.CurrentFactsUnavailable)
        {
            return NoticeRecipientNoSendProof.ValidLedger(batch, exclusions[0], selectionHash);
        }
        return exclusions.Length == 1 && exclusions[0].Revision == batch.Revision &&
            exclusions[0].DeliveryId == Identity.For(batch.Id, batch.Revision.ToString(), id) &&
            exclusions[0].At >= batch.NoticesStartedAt && exclusions[0].Reason != NoticeExclusionReason.None &&
            exclusions[0].Reason == ExclusionReason(id, evidence);
    }

    internal static bool RequiresReview(CleanupBatch batch, string id, NoticeRecipientEvidence evidence)
    {
        var people = evidence.People;
        if (batch.NoticeExclusions.Any(exclusion => exclusion.PersonId == id))
        {
            if (!ReviewedExclusion(batch, id, evidence))
            {
                return true;
            }
            if (batch.NoticeExclusions.Single(exclusion => exclusion.PersonId == id).Reason is NoticeExclusionReason.SystemIdentity or NoticeExclusionReason.AdministratorDecision)
            {
                return false;
            }
        }
        bool Invalid(Person person) => person.LibraryAccessInvalidatedAt is { } accessChanged &&
            (batch.NoticesStartedAt is null || accessChanged >= batch.NoticesStartedAt) || person.IsSystemIdentity ||
            person.SystemIdentityInvalidatedAt is { } invalidated &&
            (batch.NoticesStartedAt is null || invalidated >= batch.NoticesStartedAt);
        if (people.TryGetValue(id, out var original) && Invalid(original))
        {
            return true;
        }
        return people.TryGetValue(Identity.PersonId(id, people), out var canonical) && Invalid(canonical);
    }

    internal static bool TemporarilyUnavailable(string id, NoticeRecipientEvidence evidence, DateTimeOffset now, CleanupBatch? batch = null)
    {
        var people = evidence.People;
        if (batch is not null && ReviewedExclusion(batch, id, evidence))
        {
            return false;
        }
        if (!people.TryGetValue(Identity.PersonId(id, people), out var person) || person.LibraryGrants is null)
        {
            return false;
        }
        if (batch is null || batch.Targets.Any(target => target.LibraryIds.Length == 0))
        {
            return !LibraryAccessRules.RequirementsAvailable(person, [], now);
        }
        return batch.Targets.Any(target => target.LibraryIds.Any(library => person.AllowedLibraryIds.Contains(library)) &&
            !target.LibraryIds.Any(library => LibraryAccessRules.Allows(person, library, now)));
    }

    internal static async Task<Dictionary<string, Person>> EnsureAsync(IReportingStore store, CleanupBatch batch, CancellationToken ct, DateTimeOffset? now = null,
        IReadOnlyDictionary<string, ReportDelivery>? pendingExclusions = null)
    {
        if (batch.NoticeRecipientIds.Length == 0)
        {
            return new(StringComparer.Ordinal);
        }
        var evidence = await PeopleAsync(store, ct).ConfigureAwait(false);
        var selectionHash = NoticeRecipientAcknowledgementBinding.Scope(batch, []);
        foreach (var exclusion in batch.NoticeExclusions)
        {
            var delivery = pendingExclusions?.GetValueOrDefault(exclusion.DeliveryId) ??
                await store.ReadAsync<ReportDelivery>(exclusion.DeliveryId, ct).ConfigureAwait(false);
            if (!ReviewedExclusion(batch, exclusion.PersonId, evidence, selectionHash) || delivery is null || delivery.BatchId != batch.Id ||
                delivery.BatchRevision != batch.Revision || delivery.PersonId != exclusion.PersonId ||
                delivery.Status != DeliveryStatus.Excluded || delivery.ExclusionReason != exclusion.Reason ||
                delivery.SmtpAttemptCount != 0 || delivery.SmtpAttemptedAt is not null || delivery.SmtpClaimId is not null || delivery.SentAt is not null || delivery.ExcludedAt != exclusion.At)
            {
                throw new ReportingException("A captured exclusion changed or contains prior send evidence. Review recipients and prepare a new notice revision.", 409);
            }
            if (exclusion.Reason == NoticeExclusionReason.CurrentFactsUnavailable &&
                !NoticeRecipientNoSendProof.MatchesDelivery(batch, exclusion, delivery))
            {
                throw new ReportingException("A not-notified record is no longer body-free or never-attempted.", 409);
            }
        }
        if (!await CurrentReadinessAsync(store, batch, evidence, now ?? DateTimeOffset.UtcNow, ct).ConfigureAwait(false))
        {
            throw new ReportingException("Captured recipient permissions need a fresh provider verification. No notice deadline or approval was changed.", 409);
        }
        return evidence.People;
    }
}
