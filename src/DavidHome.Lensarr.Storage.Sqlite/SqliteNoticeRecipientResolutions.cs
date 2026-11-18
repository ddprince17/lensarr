using System.Text.Json;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>Explicit recipient-only resolution under a fresh canonical writer transaction, without replacing prior mail or capabilities.</summary>
public sealed class SqliteNoticeRecipientResolutions(string path, TimeProvider clock, NoticeChangeSignal? signal = null) : INoticeRecipientResolutions
{
    /// <inheritdoc />
    public async Task<NoticeHeldRecipientReview> ReviewAsync(string batchId, string personId, CancellationToken ct)
    {
        await using var connection = await OpenAsync(false, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        var facts = await ContextAsync(connection, transaction, batchId, personId, ct).ConfigureAwait(false);
        return new(facts.Batch.Revision, facts.Fingerprint, facts.Status.Reason, facts.Status.CanApprove, facts.Status.CanExclude,
            facts.Blocker, facts.Status.Report is { } report ? report.Requested.Length + report.Other.Length : 0,
            facts.Batch.Targets.Count, facts.Person?.LibraryAccessInvalidatedAt);
    }

    /// <inheritdoc />
    public Task<NoticeRecipientStatus> ApproveAsync(string batchId, string personId, int revision, string fingerprint, string actor, CancellationToken ct) =>
        ResolveAsync(batchId, personId, revision, fingerprint, false, null, actor, ct);

    /// <inheritdoc />
    public Task<NoticeRecipientStatus> ExcludeAsync(string batchId, string personId, int revision, string fingerprint, string reason, string actor, CancellationToken ct) =>
        ResolveAsync(batchId, personId, revision, fingerprint, true, reason, actor, ct);

    private async Task<NoticeRecipientStatus> ResolveAsync(string batchId, string personId, int revision, string fingerprint, bool noSend, string? reason, string actor, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(actor) || string.IsNullOrWhiteSpace(fingerprint) || fingerprint.Length != 64 || !fingerprint.All(Uri.IsHexDigit) || revision < 0)
        {
            throw new ReportingException("Open this captured recipient's current review before confirming.");
        }
        reason = reason?.Trim();
        if (noSend && (reason is null || reason.Length is < 3 or > 1000 || reason.Any(character => char.IsControl(character) && character is not ('\n' or '\r' or '\t'))))
        {
            throw new ReportingException("Explain the No Send decision in 3 to 1000 characters.");
        }
        await using var connection = await OpenAsync(true, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        var facts = await ContextAsync(connection, transaction, batchId, personId, ct).ConfigureAwait(false);
        if (facts.Batch.Revision != revision || !NoticeTokens.Equal(facts.Fingerprint, fingerprint))
        {
            throw Conflict("Current recipient facts, plan or delivery history changed. Reopen this recipient's review; nothing was changed.", personId, NoticePreparationReason.ReviewChanged);
        }
        if (facts.Blocker is not null || (noSend ? !facts.Status.CanExclude : !facts.Status.CanApprove))
        {
            throw Conflict(facts.Blocker ?? "This current recipient cannot be resolved by the requested action.", personId,
                facts.Status.HasDeliveryHistory ? NoticePreparationReason.HistoryPresent : NoticePreparationReason.ReviewUnavailable);
        }
        var now = clock.GetUtcNow();
        var changes = new List<StoredChange>();
        NoticeRecipientStatus result;
        if (noSend)
        {
            var held = facts.Delivery ?? NoticePreparationHolds.Create(facts.Batch, personId, facts.Status, now);
            var delivery = held with
            {
                Status = DeliveryStatus.Excluded,
                ExclusionReason = NoticeExclusionReason.AdministratorDecision,
                ExcludedAt = now,
                Error = "Not notified: an administrator explicitly resolved this never-attempted obligation with No Send."
            };
            var entry = new NoticeRecipientExclusion(personId, NoticeExclusionReason.AdministratorDecision, revision, delivery.Id, now)
            {
                Actor = actor,
                ReviewReason = reason,
                ReviewFingerprint = fingerprint,
                FrozenSelectionHash = NoticeRecipientAcknowledgementBinding.Scope(facts.Batch, [])
            };
            changes.Add(ModelJson.Change(delivery));
            changes.Add(ModelJson.Change(facts.Batch with { NoticeExclusions = [.. facts.Batch.NoticeExclusions, entry] }));
            result = facts.Status with { Disposition = "existing", Reason = "administratorNoSend", Action = "none", DeliveryStatus = DeliveryStatus.Excluded, CanApprove = false, CanExclude = false };
        }
        else
        {
            var person = facts.Person!;
            var acknowledgement = new NoticeRecipientAcknowledgement
            {
                Id = NoticeRecipientAcknowledgementBinding.Id(facts.Batch, personId),
                BatchId = batchId,
                Revision = revision,
                PersonId = personId,
                CapturedAt = facts.Batch.NoticesStartedAt!.Value,
                NoticeDays = facts.Batch.NoticeDays,
                PreferenceFingerprint = NoticeTokens.Preferences(person),
                PrivacyEpoch = person.LibraryAccessInvalidatedAt,
                IdentityEpoch = person.SystemIdentityInvalidatedAt,
                ScopeHash = facts.Scope,
                SelectionHash = NoticeRecipientAcknowledgementBinding.Scope(facts.Batch, []),
                ApprovedAt = now,
                Actor = actor
            };
            if (!NoticeRecipientAcknowledgementBinding.Valid(acknowledgement, false, facts.Batch, person, facts.Scope, now))
            {
                throw Conflict("The current identity, privacy epoch or scope cannot be approved. No permission or waiting period was changed.", personId, NoticePreparationReason.ReviewUnavailable);
            }
            changes.Add(ModelJson.Change(acknowledgement));
            result = facts.Status with { Disposition = "eligible", Reason = "eligible", Action = "none", RequiresReview = false, ReviewAcknowledged = true, CanApprove = false, CanExclude = false };
        }
        changes.Add(ModelJson.Change(new AuditEntry
        {
            At = now,
            Actor = actor,
            Action = noSend ? "notice.recipient.not-notified" : "notice.recipient.current-facts-approved",
            Detail = JsonSerializer.Serialize(new
            {
                BatchId = batchId,
                Revision = revision,
                PersonId = personId,
                Reason = reason,
                ReviewFingerprint = fingerprint,
                CapturedAt = facts.Batch.NoticesStartedAt,
                facts.Batch.NoticeDays,
                Notified = false,
                SmtpAttempts = 0
            }, ModelJson.Options)
        }));
        var projection = new ReportingChanges();
        foreach (var change in changes)
        {
            var before = change.Type == nameof(CleanupBatch) ? ModelJson.Change(facts.Batch).Json :
                change.Type == nameof(ReportDelivery) && facts.Delivery is not null ? ModelJson.Change(facts.Delivery).Json : null;
            projection.Add(change, before);
            await SqliteReportingStore.WriteDocumentAsync(connection, transaction, change, ct, insertOnly: before is null).ConfigureAwait(false);
        }
        await new ReportingProjection(connection, transaction).ApplyAsync(projection, ct).ConfigureAwait(false);
        if (clock.GetUtcNow() < now || !noSend && (facts.Person is not { } currentPerson ||
            facts.Requirements.Any(alternatives => !alternatives.Any(library => LibraryAccessRules.Allows(currentPerson, library, clock.GetUtcNow()))) ||
            currentPerson.LibraryAccessInvalidatedAt > clock.GetUtcNow()))
        {
            throw Conflict("The current privacy epoch is not available for approval yet. Nothing was changed.", personId, NoticePreparationReason.ReviewChanged);
        }
        ct.ThrowIfCancellationRequested();
        transaction.Commit();
        signal?.Committed(changes.Select(change => change.Type));
        return result;
    }

    private async Task<(CleanupBatch Batch, Person? Person, ReportDelivery? Delivery, NoticeRecipientStatus Status, string Scope, string Fingerprint, string? Blocker, string[][] Requirements)> ContextAsync(
        SqliteConnection connection, SqliteTransaction transaction, string batchId, string personId, CancellationToken ct)
    {
        var batch = (await ReportingDb.ReadAsync<CleanupBatch>(connection, transaction,
            "SELECT json FROM documents WHERE type='CleanupBatch' AND id=$id", ct, ("$id", batchId)).ConfigureAwait(false)).SingleOrDefault()
            ?? throw new ReportingException("Cleanup plan not found.", 404);
        if (batch.NoticeRecipientIds.Count(id => id == personId) != 1)
        {
            throw new ReportingException("Captured recipient not found.", 404);
        }
        var cancellation = (await ReportingDb.ReadAsync<CleanupCancellation>(connection, transaction,
            "SELECT json FROM documents WHERE type='CleanupCancellation' AND id=$id", ct, ("$id", batchId)).ConfigureAwait(false)).SingleOrDefault();
        var recipients = await ReportingNoticeRecipients.ReadAsync(connection, transaction, [personId], ct).ConfigureAwait(false);
        var person = recipients.People.SingleOrDefault(person => person.Id == personId);
        var id = Identity.For(batchId, batch.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture), personId);
        var delivery = (await ReportingDb.ReadAsync<ReportDelivery>(connection, transaction,
            "SELECT json FROM documents WHERE type='ReportDelivery' AND id=$id", ct, ("$id", id)).ConfigureAwait(false)).SingleOrDefault();
        var inventory = await ReportingReports.InventoryAsync(connection, transaction, batch, ct, true).ConfigureAwait(false);
        var verified = NoticeRecipientReviewProof.Matches(batch, inventory);
        var impacts = ReportService.SharedImpacts(batch, inventory);
        var requirements = batch.Targets.Select(target => target.LibraryIds.Concat(impacts.GetValueOrDefault(target.ItemKey) ?? []).Distinct(StringComparer.Ordinal).ToArray()).ToArray();
        var scope = NoticeRecipientAcknowledgementBinding.Scope(batch, requirements);
        var approvals = await ReportingNoticeAcknowledgements.ReadAsync(connection, transaction, batch with { NoticeRecipientIds = [personId] }, ct).ConfigureAwait(false);
        var history = (await ReportingNoticeRecipientHistory.ReadAsync(connection, transaction, batchId, [personId], ct).ConfigureAwait(false)).Contains(personId);
        var classified = NoticeRecipientSafety.Dispositions(batch with { NoticeRecipientIds = [personId] }, recipients.Connections, recipients.Accounts, recipients.People,
            requirements, clock.GetUtcNow(), approvals)[personId];
        var status = NoticeRecipientDisposition.Classify(batch, personId, person, classified.SystemIdentity, history, delivery, requirements, clock.GetUtcNow(),
            approvals.Items.SingleOrDefault(), approvals.RevokedIds.Length > 0);
        var blocker = batch.Status != BatchStatus.Notices || batch.NoticesStartedAt is null || batch.NoticesCompletedAt is not null || batch.DeleteAfter is not null ||
            batch.ExecutionReviewId is not null || batch.ExecutionConfirmedAt is not null || batch.CancellationRequestedAt is not null || cancellation?.Revision == batch.Revision ||
            batch.Targets.Any(target => target.Status != TargetStatus.Pending || target.AttemptedAt is not null || target.Actions.Count > 0) || batch.NoticesStartedAt > clock.GetUtcNow()
            ? "Recipient resolution is available only in Notices before waiting, cancellation or execution. Review the existing plan and delivery history." :
            !verified ? "The exact frozen sources or physical assets changed. Review the cleanup plan; recipient review cannot widen or replace them." :
            history ? "Prior SMTP or private-link activity cannot be ruled out from this recipient's stored history. Review existing deliveries and the plan; it cannot be replaced here." :
            delivery is null && status.Disposition is not ("heldReview" or "heldBlocked") || delivery is not null &&
                (delivery.Status != DeliveryStatus.ReviewRequired || delivery.SmtpAttemptCount != 0 || delivery.SmtpCycleStartAttemptCount != 0 || delivery.SmtpClaimId is not null ||
                delivery.SmtpAttemptedAt is not null || delivery.SentAt is not null || delivery.PublicNoticeGrantId is not null || delivery.NoticeContentCiphertext.Length > 0 ||
                delivery.Html.Length > 0 || delivery.Subject.Length > 0 || delivery.Recipient.Length > 0 || delivery.NextAttemptAt is not null)
                ? "This recipient does not have a current held obligation with proven no-attempt, no-capability history." : null;
        if (blocker is not null)
        {
            status = status with { CanApprove = false, CanExclude = false };
        }
        if (approvals.Items.Length > 0)
        {
            status = status with { CanApprove = false };
        }
        if (person is { MergedIntoId: null, IsSystemIdentity: false, ReportEnabled: true } && !classified.SystemIdentity)
        {
            var built = await ReportingReports.BuildAsync(connection, transaction, batch, [person], ct, inventory, clock.GetUtcNow()).ConfigureAwait(false);
            var report = built.Reports.SingleOrDefault();
            if (report is not null)
            {
                status = status with { Report = report, Artwork = ReportingReports.Artwork(report, batch, built.Snapshot, built.Impacts) };
                if (report.IdentityVerificationFailed || report.Requested.Length + report.Other.Length != batch.Targets.Count || batch.Targets.Count == 0)
                {
                    status = status with { CanApprove = false, Disposition = "heldBlocked", Reason = "frozenSelectionUnauthorized", Action = "openCleanup" };
                }
            }
        }
        var fingerprint = CleanupActions.Hash(new
        {
            Domain = "lensarr.notice.held-recipient-review.v1",
            Batch = batch,
            Person = person,
            Delivery = delivery,
            Scope = scope,
            Verified = verified,
            History = history,
            Reason = status.Reason,
            Blocker = blocker,
            Accounts = recipients.Accounts.OrderBy(account => account.Id, StringComparer.Ordinal),
            Connections = recipients.Connections.OrderBy(connection => connection.Id, StringComparer.Ordinal),
            Approvals = approvals
        });
        return (batch, person, delivery, status, scope, fingerprint, blocker, requirements);
    }

    private async Task<SqliteConnection> OpenAsync(bool write, CancellationToken ct)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = write ? SqliteOpenMode.ReadWrite : SqliteOpenMode.ReadOnly,
            DefaultTimeout = 5
        }.ToString());
        try
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
            await ReportingDb.ConfigureAsync(connection, ct).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static ReportingException Conflict(string message, string personId, NoticePreparationReason reason) => NoticePreparationErrors.Create(message,
        new(NoticePreparationKind.RecipientBlocked, reason, personId,
            reason == NoticePreparationReason.HistoryPresent ? NoticePreparationAction.ReviewDeliveries : NoticePreparationAction.ReviewRecipients));
}
