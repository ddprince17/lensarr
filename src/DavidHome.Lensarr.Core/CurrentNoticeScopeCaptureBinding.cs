using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Creates and validates new-send-only current permission captures without minting administrator approval.</summary>
public static class CurrentNoticeScopeCaptureBinding
{
    /// <summary>Stable revocation record key for one exact plan/revision/person capture.</summary>
    public static string RevocationId(CurrentNoticeScopeCapture capture) => Identity.For("notice.current-scope.revoked.v1", capture.BatchId,
        capture.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture), capture.PersonId);

    /// <summary>Compares independently deserialized captures by value, including their nested qualified scope alternatives.</summary>
    public static bool Same(CurrentNoticeScopeCapture? left, CurrentNoticeScopeCapture? right)
    {
        if (left is null || right is null)
        {
            return left is null && right is null;
        }
        var scalarLeft = left with { QualifiedScopeRequirements = [] };
        var scalarRight = right with { QualifiedScopeRequirements = [] };
        return scalarLeft == scalarRight && left.QualifiedScopeRequirements.Length == right.QualifiedScopeRequirements.Length &&
            left.QualifiedScopeRequirements.Zip(right.QualifiedScopeRequirements).All(pair =>
                pair.First.Order(StringComparer.Ordinal).SequenceEqual(pair.Second.Order(StringComparer.Ordinal), StringComparer.Ordinal));
    }

    /// <summary>Captures exact current canonical facts and qualified frozen scope for one new notice envelope.</summary>
    public static CurrentNoticeScopeCapture Create(CleanupBatch batch, Person person, string[][] requirements, DateTimeOffset now)
    {
        return new()
        {
            BatchId = batch.Id,
            Revision = batch.Revision,
            PersonId = person.Id,
            NoticesStartedAt = batch.NoticesStartedAt,
            NoticeDays = batch.NoticeDays,
            PreferenceFingerprint = NoticeTokens.Preferences(person),
            PrivacyEpoch = person.LibraryAccessInvalidatedAt,
            IdentityEpoch = person.SystemIdentityInvalidatedAt,
            SelectionHash = NoticeRecipientAcknowledgementBinding.Scope(batch, []),
            ScopeHash = NoticeRecipientAcknowledgementBinding.Scope(batch, requirements),
            QualifiedScopeRequirements = requirements.Select(alternatives => alternatives.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray()).ToArray(),
            CapturedAt = now,
            ValidUntil = ValidUntil(person, requirements, now)
        };
    }

    /// <summary>Validates the stored plan-wide scope and exact current person facts.</summary>
    public static bool Valid(CurrentNoticeScopeCapture? capture, CleanupBatch batch, Person person, DateTimeOffset now) =>
        capture is not null && Valid(capture, batch, person, capture.QualifiedScopeRequirements, now);

    /// <summary>Validates that the exact newly captured identity, preferences, frozen selection, and permissions remain current.</summary>
    public static bool Valid(CurrentNoticeScopeCapture? capture, CleanupBatch batch, Person person, string[][] requirements, DateTimeOffset now)
    {
        return batch.Status is BatchStatus.Notices or BatchStatus.Waiting && capture is not null &&
            Matches(capture, batch, person, requirements, now);
    }

    // Only an existing obligation can use this check. Mail and private links retain their
    // separate Notices/Waiting phase and deadline gates in Valid and NoticeLinkLifetime.
    internal static bool ValidForReadiness(CurrentNoticeScopeCapture capture, CleanupBatch batch, Person person, DateTimeOffset now) =>
        batch.Status is BatchStatus.Notices or BatchStatus.Waiting or BatchStatus.Ready or BatchStatus.Queued &&
        Matches(capture, batch, person, capture.QualifiedScopeRequirements, now);

    private static bool Matches(CurrentNoticeScopeCapture capture, CleanupBatch batch, Person person, string[][] requirements, DateTimeOffset now)
    {
        return
            batch.NoticeDays is >= 0 and <= 3650 &&
            batch.CancellationRequestedAt is null &&
            (batch.Status == BatchStatus.Notices && batch.DeleteAfter is null && batch.NoticesCompletedAt is null ||
                batch.Status != BatchStatus.Notices && batch.NoticesCompletedAt is { } completedAt &&
                batch.DeleteAfter is { } deleteAfter && deleteAfter - completedAt == TimeSpan.FromDays(batch.NoticeDays)) &&
            batch.NoticesStartedAt is not null && batch.NoticeRecipientIds.Contains(person.Id) &&
            capture.BatchId == batch.Id && capture.Revision == batch.Revision && capture.PersonId == person.Id &&
            capture.NoticesStartedAt == batch.NoticesStartedAt && capture.NoticeDays == batch.NoticeDays &&
            capture.CapturedAt >= batch.NoticesStartedAt && capture.CapturedAt <= now &&
            capture.IdentityEpoch == person.SystemIdentityInvalidatedAt && capture.PrivacyEpoch == person.LibraryAccessInvalidatedAt &&
            // Evidence must have been current at capture. The live checks below require fresh
            // grants for the same scope after renewal and the original permission/identity epochs.
            (capture.ValidUntil is null || capture.CapturedAt < capture.ValidUntil.Value) &&
            NoticeTokens.Equal(capture.PreferenceFingerprint, NoticeTokens.Preferences(person)) &&
            NoticeTokens.Equal(capture.SelectionHash, NoticeRecipientAcknowledgementBinding.Scope(batch, [])) &&
            NoticeTokens.Equal(capture.ScopeHash, NoticeRecipientAcknowledgementBinding.Scope(batch, capture.QualifiedScopeRequirements)) &&
            NoticeTokens.Equal(capture.ScopeHash, NoticeRecipientAcknowledgementBinding.Scope(batch, requirements)) &&
            person.MergedIntoId is null && !person.IsSystemIdentity &&
            (person.SystemIdentityInvalidatedAt is null || person.SystemIdentityInvalidatedAt < batch.NoticesStartedAt) &&
            person.ReportEnabled && person.LibraryAccessConfirmed &&
            LibraryAccessRules.RequirementsAvailable(person, capture.QualifiedScopeRequirements, now) &&
            LibraryAccessRules.RequirementsAvailable(person, requirements, now);
    }

    private static DateTimeOffset? ValidUntil(Person person, string[][] requirements, DateTimeOffset now)
    {
        if (person.LibraryGrants is null)
        {
            return null;
        }
        if (requirements.Length == 0)
        {
            return person.LibraryGrants.Where(grant => grant.ValidUntil is not null).Select(grant => grant.ValidUntil).Min();
        }
        var itemDeadlines = new List<DateTimeOffset>();
        foreach (var alternatives in requirements)
        {
            var deadlines = person.LibraryGrants.Where(grant => alternatives.Contains(grant.LibraryId, StringComparer.Ordinal) &&
                (grant.ValidUntil is null || now < grant.ValidUntil)).Select(grant => grant.ValidUntil).ToArray();
            if (deadlines.Length == 0)
            {
                return now;
            }
            var latest = deadlines.Any(deadline => deadline is null) ? (DateTimeOffset?)null : deadlines.Max();
            if (latest is { } finite)
            {
                itemDeadlines.Add(finite);
            }
        }
        return itemDeadlines.Count == 0 ? null : itemDeadlines.Min();
    }
}
