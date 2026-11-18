using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Classifies current captured facts without rendering mail, changing privacy epochs or inferring historical grants.</summary>
public static class NoticeRecipientDisposition
{
    /// <summary>Combines independent contact, eligibility, privacy and durable-history facts into one truthful UI partition.</summary>
    /// <param name="batch">The unchanged captured plan.</param>
    /// <param name="id">The captured identity.</param>
    /// <param name="person">That exact current canonical identity, or null.</param>
    /// <param name="provenSystem">Current provider evidence, never a marker alone.</param>
    /// <param name="history">Any historical claim, attempt or capability, including revoked capabilities.</param>
    /// <param name="delivery">The existing current-revision delivery.</param>
    /// <param name="requirements">Exact frozen target scopes plus proven complete physical-impact alternatives.</param>
    /// <param name="now">The coherent authoritative read or writer clock.</param>
    /// <param name="acknowledgement">Only an explicit approval for this captured recipient, never a fallback for old mail.</param>
    /// <param name="acknowledgementRevoked">Whether that approval was permanently invalidated.</param>
    /// <param name="scopeHash">An optional once-per-snapshot complete qualified-scope hash.</param>
    /// <param name="selectionHash">An optional once-per-snapshot original frozen-selection hash.</param>
    /// <param name="allowCurrentCaptureCandidate">Whether this new-send preflight may capture current facts for an untouched first send.</param>
    /// <param name="currentCaptureRevoked">Whether a durable epoch change permanently invalidated the new-send capture.</param>
    /// <returns>A current disposition; it is not queue or deletion authority.</returns>
    public static NoticeRecipientStatus Classify(CleanupBatch batch, string id, Person? person, bool provenSystem, bool history,
        ReportDelivery? delivery, string[][] requirements, DateTimeOffset now, NoticeRecipientAcknowledgement? acknowledgement = null, bool acknowledgementRevoked = true,
        string? scopeHash = null, string? selectionHash = null, bool allowCurrentCaptureCandidate = false, bool currentCaptureRevoked = false)
    {
        var missing = PersonEmail.Normalize(person?.Email) is null;
        var changed = person is not null && (person.LibraryAccessInvalidatedAt is { } access &&
            (batch.NoticesStartedAt is null || access >= batch.NoticesStartedAt) || person.SystemIdentityInvalidatedAt is { } identity &&
            (batch.NoticesStartedAt is null || identity >= batch.NoticesStartedAt));
        var sameIdentity = person is not null && person.Id == id && person.MergedIntoId is null;
        var system = sameIdentity && provenSystem;
        var scopes = sameIdentity && requirements.Length > 0 && requirements.All(alternatives =>
            alternatives.Any(library => LibraryAccessRules.Allows(person!, library, now)));
        var identityChanged = !sameIdentity || person!.SystemIdentityInvalidatedAt is { } identityAt &&
            (batch.NoticesStartedAt is null || identityAt >= batch.NoticesStartedAt);
        var approved = acknowledgement is not null && sameIdentity && NoticeRecipientAcknowledgementBinding.Valid(acknowledgement, acknowledgementRevoked, batch, person!,
            scopeHash ?? NoticeRecipientAcknowledgementBinding.Scope(batch, requirements), now, selectionHash);
        var currentCapture = !currentCaptureRevoked && delivery?.CurrentNoticeScopeCapture is { } capture && sameIdentity &&
            CurrentNoticeScopeCaptureBinding.Valid(capture, batch, person!, requirements, now);
        var cleanHold = delivery is
        {
            Status: DeliveryStatus.ReviewRequired, SmtpAttemptCount: 0, SmtpAttemptedAt: null, SmtpClaimId: null,
            SentAt: null, PublicNoticeGrantId: null, NoticeContentCiphertext.Length: 0, Html.Length: 0, Subject.Length: 0, Recipient.Length: 0,
            RecipientAcknowledgementId: null
        };
        var currentCaptureCandidate = allowCurrentCaptureCandidate && sameIdentity && !system && !identityChanged && person!.ReportEnabled &&
            scopes && !missing && person.LibraryAccessInvalidatedAt is { } privacyEpoch && batch.NoticesStartedAt is { } started &&
            privacyEpoch >= started && (delivery is null || cleanHold);
        var priorHold = delivery?.Status == DeliveryStatus.ReviewRequired && !approved && !currentCapture && !currentCaptureCandidate;
        var noSend = delivery is not null && batch.NoticeExclusions.Any(entry => entry.PersonId == id &&
            NoticeRecipientNoSendProof.ValidLedger(batch, entry, selectionHash) && NoticeRecipientNoSendProof.MatchesDelivery(batch, entry, delivery));
        var currentFactsNotNotified = noSend && batch.NoticeExclusions.Any(entry => entry.PersonId == id &&
            entry.Reason == NoticeExclusionReason.CurrentFactsUnavailable);
        var exclusionChanged = delivery?.Status == DeliveryStatus.Excluded && !noSend && (delivery.ExclusionReason switch
        {
            NoticeExclusionReason.MissingEmail => !missing || !sameIdentity || person?.ReportEnabled != true || person.LibraryAccessConfirmed != true,
            NoticeExclusionReason.SystemIdentity => !system,
            _ => true
        });
        var approvalUnavailable = delivery?.RecipientAcknowledgementId is not null && !approved;
        var noSendEntry = batch.NoticeExclusions.SingleOrDefault(entry => entry.PersonId == id);
        var noSendReason = noSendEntry?.Reason == NoticeExclusionReason.CurrentFactsUnavailable
            ? noSendEntry.ReasonCode ?? "notNotified" : "administratorNoSend";
        var reason = noSend ? noSendReason : exclusionChanged ? "exclusionChanged" : approvalUnavailable ? "approvalRevoked" : currentCaptureRevoked ? "currentCaptureRevoked" : !sameIdentity ? "identityChanged" : system ? "systemIdentity" : identityChanged ? "identityChanged" : person!.IsSystemIdentity ? "identityUnverified" :
            !person.ReportEnabled ? "noticesDisabled" : !scopes ?
                person.LibraryGrants is { Length: > 0 } && requirements.Any(alternatives => alternatives.Any(library =>
                    person.LibraryGrants.Any(grant => grant.LibraryId == library && grant.ValidUntil <= now))) ? "accessStale" :
                    !LibraryAccessRules.Available(person, now) ? "accessUnavailable" : "frozenSelectionUnauthorized" :
            missing ? "missingEmail" : approved || currentCapture || currentCaptureCandidate ? "eligible" : changed ? "accessChanged" : priorHold ? delivery!.PreparationReason ?? "preferencesChanged" : "eligible";
        var validHuman = sameIdentity && !person!.IsSystemIdentity && !system && !identityChanged && person.ReportEnabled && scopes;
        var excludable = system || validHuman && missing && !changed;
        var currentQueued = currentCapture && delivery is
        {
            Status: DeliveryStatus.Queued, SmtpAttemptCount: 0, SmtpAttemptedAt: null,
            SmtpClaimId: null, SentAt: null, PublicNoticeGrantId: not null, NoticeContentCiphertext.Length: > 0
        };
        var existing = delivery is not null && delivery.Status != DeliveryStatus.ReviewRequired && !currentQueued;
        var disposition = currentFactsNotNotified ? "notNotified" : existing ? "existing" : excludable ? "excludable" :
            validHuman && !approved && !currentCapture && !currentCaptureCandidate && (changed || priorHold) ? "heldReview" : reason == "eligible" ? "eligible" : "heldBlocked";
        var canResolve = batch.Status == BatchStatus.Notices && batch.NoticesStartedAt is not null && batch.NoticesCompletedAt is null &&
            batch.DeleteAfter is null && batch.CancellationRequestedAt is null && batch.ExecutionReviewId is null && batch.ExecutionConfirmedAt is null &&
            !history && !existing && disposition is "heldReview" or "heldBlocked";
        return new()
        {
            PersonId = id,
            Name = !string.IsNullOrWhiteSpace(person?.Name) ? person.Name : !string.IsNullOrWhiteSpace(delivery?.RecipientName)
                ? delivery.RecipientName : "Unavailable captured recipient",
            Disposition = disposition,
            Reason = reason,
            Action = noSend ? "none" : exclusionChanged || approvalUnavailable || currentCaptureRevoked ? "reviewDeliveries" : history ? "reviewDeliveries" : disposition == "heldReview" && validHuman && !missing ? "reviewRecipients" :
                reason is "frozenSelectionUnauthorized" or "identityChanged" or "identityUnverified" ? "openCleanup" : reason == "eligible" || excludable ? "none" : "openPeople",
            MissingEmail = missing,
            SystemIdentity = system,
            RequiresReview = !noSend && !approved && !currentCapture && !currentCaptureCandidate && (exclusionChanged || approvalUnavailable || currentCaptureRevoked || changed || priorHold && delivery!.PreparationReviewRequired || !sameIdentity || person?.IsSystemIdentity == true && !system),
            ReviewAcknowledged = approved,
            HasDeliveryHistory = history,
            DeliveryStatus = delivery?.Status,
            CanApprove = canResolve && validHuman && !missing && !approved && (person!.LibraryAccessInvalidatedAt is null || person.LibraryAccessInvalidatedAt <= now),
            CanExclude = canResolve
        };
    }
}
