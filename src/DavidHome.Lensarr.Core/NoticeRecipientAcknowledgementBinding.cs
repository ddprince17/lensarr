using System.Text.Json;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Checks only explicit new-recipient approval references; null references never gain replacement authority.</summary>
public static class NoticeRecipientAcknowledgementBinding
{
    /// <summary>The unique approval slot for one captured person and revision.</summary>
    public static string Id(CleanupBatch batch, string personId) => Identity.For("notice.recipient.acknowledgement.v1", batch.Id,
        batch.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture), personId);

    /// <summary>Hashes complete original frozen targets and connection-qualified alternatives without exposing raw asset keys.</summary>
    public static string Scope(CleanupBatch batch, string[][] requirements) => CleanupActions.Hash(new
    {
        Domain = "lensarr.notice.recipient-acknowledgement-scope.v1",
        batch.Id,
        batch.Revision,
        batch.NoticesStartedAt,
        batch.NoticeDays,
        Targets = batch.Targets.OrderBy(target => target.ItemKey, StringComparer.Ordinal).Select(target => new
        {
            target.ItemKey,
            target.ParentTitleKey,
            target.ScopeKind,
            target.SeasonNumber,
            target.EpisodeNumber,
            target.Fingerprint,
            Sources = target.SourceItemIds.Order(StringComparer.Ordinal),
            Leaves = target.EpisodeSourceItemIds.Order(StringComparer.Ordinal),
            Libraries = target.LibraryIds.Order(StringComparer.Ordinal),
            Assets = target.AssetKeys.Order(StringComparer.Ordinal)
        }),
        Requirements = requirements.Select(ids => ids.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray())
            .OrderBy(ids => JsonSerializer.Serialize(ids), StringComparer.Ordinal)
    });

    /// <summary>Validates exact immutable bindings and durable revocation before any new authority or SMTP claim.</summary>
    public static bool Valid(NoticeRecipientAcknowledgement? acknowledgement, bool revoked, CleanupBatch batch, Person person,
        string scopeHash, DateTimeOffset now, string? selectionHash = null) => acknowledgement is not null && !revoked &&
        acknowledgement.Id == Id(batch, person.Id) && acknowledgement.BatchId == batch.Id && acknowledgement.Revision == batch.Revision &&
        acknowledgement.PersonId == person.Id && acknowledgement.CapturedAt == batch.NoticesStartedAt && acknowledgement.NoticeDays == batch.NoticeDays &&
        acknowledgement.PrivacyEpoch == person.LibraryAccessInvalidatedAt && acknowledgement.IdentityEpoch == person.SystemIdentityInvalidatedAt &&
        acknowledgement.ApprovedAt <= now && acknowledgement.ApprovedAt >= batch.NoticesStartedAt &&
        acknowledgement.ApprovedAt >= person.LibraryAccessInvalidatedAt.GetValueOrDefault(DateTimeOffset.MinValue) &&
        NoticeTokens.Equal(acknowledgement.PreferenceFingerprint, NoticeTokens.Preferences(person)) &&
        scopeHash.Length == 64 && NoticeTokens.Equal(acknowledgement.ScopeHash, scopeHash) &&
        NoticeTokens.Equal(acknowledgement.SelectionHash, selectionHash ?? Scope(batch, [])) &&
        batch.Status != BatchStatus.Cancelled && batch.CancellationRequestedAt is null &&
        person.MergedIntoId is null && !person.IsSystemIdentity && person.ReportEnabled && person.LibraryAccessConfirmed &&
        !(person.SystemIdentityInvalidatedAt >= batch.NoticesStartedAt) && batch.NoticeRecipientIds.Contains(person.Id);
}
