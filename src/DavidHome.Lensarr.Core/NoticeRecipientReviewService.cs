using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Contracts;

namespace DavidHome.Lensarr.Core;

/// <summary>Reviews existing notice obligations without reinterpreting prior deliveries or privacy epochs.</summary>
internal sealed class NoticeRecipientReviewService(IReportingStore store, CleanupService cleanup, OperationGate gate,
    CleanupCoordinator coordinator, TimeProvider clock, IReportingQueries queries)
{
    /// <summary>Reviews existing captured obligations without changing a plan or contacting providers.</summary>
    /// <param name="id">The notice-stage plan.</param>
    /// <param name="ct">Caller cancellation.</param>
    /// <returns>Current facts and a concurrency proof for explicit confirmation.</returns>
    public async Task<NoticeRecipientReview> ReviewRecipientsAsync(string id, CancellationToken ct)
    {
        using var lease = await gate.EnterAccountChangeAsync(ct).ConfigureAwait(false);
        return await RecipientReviewUnlockedAsync(await cleanup.RequiredAsync(id, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
    }

    /// <summary>Explicitly recaptures the same eligible recipients before any delivery or capability exists.</summary>
    /// <param name="id">The unchanged plan.</param>
    /// <param name="revision">The reviewed revision.</param>
    /// <param name="fingerprint">The reviewed current facts.</param>
    /// <param name="actor">The authenticated administrator.</param>
    /// <param name="ct">Caller cancellation.</param>
    /// <returns>The new notice revision, without queuing or starting a wait.</returns>
    public async Task<CleanupBatch> PrepareRecipientRevisionAsync(string id, int revision, string fingerprint, string actor, CancellationToken ct)
    {
        using var lease = await gate.EnterAccountChangeAsync(ct).ConfigureAwait(false);
        using var claim = await coordinator.EnterAsync(id, ct).ConfigureAwait(false);
        var batch = await cleanup.RequiredAsync(id, ct).ConfigureAwait(false);
        await cleanup.ThrowIfCancelledAsync(batch, ct).ConfigureAwait(false);
        var review = await RecipientReviewUnlockedAsync(batch, ct).ConfigureAwait(false);
        if (batch.Revision != revision || !NoticeTokens.Equal(review.Fingerprint, fingerprint))
        {
            throw new ReportingException("The plan or recipient facts changed. Open Review recipients again; your plan was not changed.", 409);
        }
        if (!review.CanPrepare)
        {
            throw new ReportingException(review.Blocker ?? "The captured recipients cannot be prepared safely.", 409);
        }
        var at = clock.GetUtcNow();
        if (review.Recipients.Any(entry => entry.Reason == "accessChanged" && entry.AccessChangedAt >= at))
        {
            throw new ReportingException("The access-change timestamp has not passed. Reopen Review recipients after the current operation completes; no revision was changed.", 409);
        }
        var updated = batch with { Revision = checked(batch.Revision + 1), NoticesStartedAt = at, NoticesStartedBy = actor };
        var audit = new AuditEntry
        {
            Id = Guid.NewGuid().ToString("N"),
            At = at,
            Actor = actor,
            Action = "batch.notice-recipients.reviewed",
            Detail = JsonSerializer.Serialize(new
            {
                BatchId = id,
                PreviousRevision = batch.Revision,
                updated.Revision,
                PreviousCapturedAt = batch.NoticesStartedAt,
                CapturedAt = at,
                updated.NoticeDays,
                Recipients = review.Recipients,
                ReviewFingerprint = review.Fingerprint
            }, ModelJson.Options)
        };
        ct.ThrowIfCancellationRequested();
        await store.CommitAsync([ModelJson.Change(updated), ModelJson.Change(audit)], ct).ConfigureAwait(false);
        return updated;
    }

    private async Task<NoticeRecipientReview> RecipientReviewUnlockedAsync(CleanupBatch batch, CancellationToken ct)
    {
        string? blocker = null;
        if (batch.Status != BatchStatus.Notices || batch.NoticesCompletedAt is not null || batch.DeleteAfter is not null ||
            batch.ExecutionReviewId is not null || batch.ExecutionConfirmedAt is not null || batch.CancellationRequestedAt is not null ||
            batch.Targets.Any(target => target.Status != TargetStatus.Pending || target.AttemptedAt is not null || target.Actions.Count > 0))
        {
            blocker = "Recipient review is available only before notices complete, waiting or execution begins. Existing delivery and waiting records must be reviewed separately.";
        }
        else if (batch.NoticeExclusions.Length > 0 || await queries.HasNoticeHistoryAsync(batch.Id, ct).ConfigureAwait(false))
        {
            blocker = "This plan already has delivery or private-link history. Review its existing deliveries and Activity log; an in-place notice revision cannot replace them.";
        }
        else if (batch.NoticeRecipientIds.Length == 0 || batch.NoticeRecipientIds.Distinct(StringComparer.Ordinal).Count() != batch.NoticeRecipientIds.Length)
        {
            blocker = "The captured recipient list is empty or ambiguous. Review the plan separately; no recipients were added or removed.";
        }
        else if (!await queries.NoticeReviewSelectionVerifiedAsync(batch.Id, ct).ConfigureAwait(false))
        {
            blocker = "The frozen selected sources or physical assets no longer match. Review the plan separately; recipient review cannot change its selection.";
        }
        var evidence = await NoticeRecipientSafety.PeopleAsync(store, ct).ConfigureAwait(false);
        var reports = (await queries.CapturedNoticeReportsAsync(batch.Id, ct).ConfigureAwait(false)).ToDictionary(report => report.PersonId);
        var entries = new List<NoticeRecipientReviewEntry>();
        var fingerprints = new List<string>();
        foreach (var id in batch.NoticeRecipientIds)
        {
            evidence.People.TryGetValue(id, out var person);
            var reason = "eligible";
            var authorized = 0;
            var total = batch.Targets.Count(target => target.Status == TargetStatus.Pending);
            if (person is null || person.MergedIntoId is not null || Identity.PersonId(id, evidence.People) != id)
            {
                reason = "identityChanged";
            }
            else if (person.IsSystemIdentity)
            {
                reason = evidence.ProvenSystemPeople.Contains(id) ? "systemIdentity" : "identityUnverified";
            }
            else if (person.SystemIdentityInvalidatedAt is { } identityAt && (batch.NoticesStartedAt is null || identityAt >= batch.NoticesStartedAt))
            {
                reason = "identityChanged";
            }
            else if (!person.ReportEnabled)
            {
                reason = "noticesDisabled";
            }
            else if (!LibraryAccessRules.Available(person, clock.GetUtcNow()))
            {
                reason = person.LibraryGrants is { Length: > 0 } && person.LibraryGrants.All(grant => grant.ValidUntil <= clock.GetUtcNow())
                    ? "accessStale" : "accessUnavailable";
            }
            else
            {
                var report = reports.GetValueOrDefault(id);
                authorized = report is null ? 0 : report.Requested.Length + report.Other.Length;
                if (report is null || report.IdentityVerificationFailed || authorized != total || total == 0)
                {
                    reason = "frozenSelectionUnauthorized";
                }
                else if (PersonEmail.Normalize(person.Email) is null)
                {
                    reason = "missingEmail";
                }
                else if (person.LibraryAccessInvalidatedAt is { } accessAt && (batch.NoticesStartedAt is null || accessAt >= batch.NoticesStartedAt))
                {
                    reason = "accessChanged";
                }
            }
            entries.Add(new(id, person?.Name ?? "Unavailable captured recipient", reason, person?.LibraryAccessInvalidatedAt, authorized, total));
            fingerprints.Add(JsonSerializer.Serialize(person, ModelJson.Options));
        }
        if (entries.Any(entry => entry.Reason is not ("eligible" or "accessChanged" or "systemIdentity" or "missingEmail")))
        {
            blocker ??= "Some captured recipients are changed, unverified or cannot currently access the complete frozen selection. Resolve the named reason before preparing a revision; no recipients were removed.";
        }
        var content = JsonSerializer.Serialize(new { Domain = "lensarr.notice-recipient-review.v1", Batch = batch, People = fingerprints, Entries = entries }, ModelJson.Options);
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
        return new(batch.Revision, batch.NoticesStartedAt, batch.NoticeDays, fingerprint, blocker is null, blocker, entries.ToArray());
    }
}
