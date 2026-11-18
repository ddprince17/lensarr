using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Preserves captured obligations except explicit audited no-send decisions for never-attempted recipients.</summary>
public static class NoticeRecipientSafety
{
    /// <summary>Revalidates a prepared queue against current scoped canonical facts; never changes recipients or delivery obligations.</summary>
    public static IReadOnlyDictionary<string, Person> ValidatePreparedQueue(CleanupBatch batch, ReportDelivery[] prepared, ReportDelivery[] complete,
        Connection[] connections, ExternalUser[] accounts, Person[] profiles, DateTimeOffset now)
    {
        var evidence = Classify(connections, accounts, profiles);
        if (RequiresReview(batch, evidence))
        {
            throw new ReportingException("Captured recipient identity or library access changed during preparation. Review recipients and delivery history; nothing was queued.", 409);
        }
        if (batch.NoticeRecipientIds.Any(id => TemporarilyUnavailable(id, evidence, now, batch)))
        {
            throw new ReportingException("Captured permissions need fresh verification. No message or waiting deadline was changed.", 409);
        }
        if (complete.Any(delivery => delivery.BatchId != batch.Id || delivery.BatchRevision != batch.Revision ||
                !batch.NoticeRecipientIds.Contains(delivery.PersonId)) || complete.GroupBy(delivery => delivery.PersonId).Any(group => group.Count() != 1))
        {
            throw new ReportingException("Existing notice records do not match the exact captured recipients. Review delivery history; nothing was changed.", 409);
        }
        foreach (var exclusion in batch.NoticeExclusions)
        {
            var delivery = complete.SingleOrDefault(delivery => delivery.Id == exclusion.DeliveryId);
            if (!ReviewedExclusion(batch, exclusion.PersonId, evidence) || delivery is null || delivery.Status != DeliveryStatus.Excluded ||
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
                delivery.Status is not (DeliveryStatus.Queued or DeliveryStatus.Excluded) || delivery.SmtpAttemptCount != 0 ||
                delivery.SmtpAttemptedAt is not null || delivery.SmtpClaimId is not null || delivery.SentAt is not null)
            {
                throw new ReportingException("A prepared notice no longer has an untouched captured recipient binding. Refresh delivery history; nothing was queued.", 409);
            }
            if (delivery.Status == DeliveryStatus.Excluded)
            {
                if (!batch.NoticeExclusions.Any(exclusion => exclusion.DeliveryId == delivery.Id))
                {
                    throw new ReportingException("An exclusion is missing its explicit reviewed ledger. Nothing was queued.", 409);
                }
                continue;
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

    private static bool ReviewedExclusion(CleanupBatch batch, string id, NoticeRecipientEvidence evidence)
    {
        var exclusions = batch.NoticeExclusions.Where(exclusion => exclusion.PersonId == id).ToArray();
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
            if (batch.NoticeExclusions.Single(exclusion => exclusion.PersonId == id).Reason == NoticeExclusionReason.SystemIdentity)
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
        foreach (var exclusion in batch.NoticeExclusions)
        {
            var delivery = pendingExclusions?.GetValueOrDefault(exclusion.DeliveryId) ??
                await store.ReadAsync<ReportDelivery>(exclusion.DeliveryId, ct).ConfigureAwait(false);
            if (!ReviewedExclusion(batch, exclusion.PersonId, evidence) || delivery is null || delivery.BatchId != batch.Id ||
                delivery.BatchRevision != batch.Revision || delivery.PersonId != exclusion.PersonId ||
                delivery.Status != DeliveryStatus.Excluded || delivery.ExclusionReason != exclusion.Reason ||
                delivery.SmtpAttemptCount != 0 || delivery.SmtpAttemptedAt is not null || delivery.SentAt is not null || delivery.ExcludedAt != exclusion.At)
            {
                throw new ReportingException("A captured exclusion changed or contains prior send evidence. Review recipients and prepare a new notice revision.", 409);
            }
        }
        if (batch.NoticeRecipientIds.Any(id => TemporarilyUnavailable(id, evidence, now ?? DateTimeOffset.UtcNow, batch)))
        {
            throw new ReportingException("Captured recipient permissions need a fresh provider verification. No notice deadline or approval was changed.", 409);
        }
        if (RequiresReview(batch, evidence))
        {
            var affected = batch.NoticeRecipientIds.Where(id => RequiresReview(batch, id, evidence)).ToArray();
            var names = affected.Take(10).Select(id => evidence.People.GetValueOrDefault(id)?.Name ?? "Unavailable captured recipient");
            var remaining = affected.Length > 10 ? $" and {affected.Length - 10} more" : "";
            throw new ReportingException($"Access or identity changed since notice preparation for {string.Join(", ", names)}{remaining}. Open Review recipients to inspect current facts and available next steps. No delivery or waiting period was changed.", 409);
        }
        return evidence.People;
    }
}
