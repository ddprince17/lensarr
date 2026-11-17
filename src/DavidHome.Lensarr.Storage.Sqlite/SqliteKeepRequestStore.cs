using System.Globalization;
using System.Text.Json;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>Atomic, bounded keep-request mutations with coherent canonical authorization and reporting projections.</summary>
/// <param name="path">The configured reporting database.</param>
/// <param name="clock">The authoritative request and deadline clock.</param>
/// <param name="changes">Optional post-commit UI wakeups; never authority.</param>
public sealed class SqliteKeepRequestStore(string path, TimeProvider clock, NoticeChangeSignal? changes = null) : IKeepRequestStore
{
    /// <inheritdoc />
    public async Task<PublicKeepBulkResult> SubmitAsync(string grantId, string proof, int[] positions, string reason, bool bulk, CancellationToken ct)
    {
        reason = KeepReasons.Normalize(reason, !bulk);
        if (positions.Length is < 1 or > 100)
        {
            throw new ReportingException("Select between one and 100 exact notice items.");
        }
        positions = positions.Distinct().ToArray();
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        var access = await SqlitePublicNoticeQueries.AccessAsync(connection, transaction, grantId, ct).ConfigureAwait(false);
        if (access is null || !PublicNoticeKeepService.Authorized(access.Grant, proof) || !NoticeLinkLifetime.Active(access, clock.GetUtcNow()))
        {
            throw Invalid();
        }
        var batch = await ReadAsync<CleanupBatch>(connection, transaction, access.Grant.BatchId, ct).ConfigureAwait(false);
        var items = await SqlitePublicNoticeQueries.VerifyKeepItemsAsync(connection, transaction, access, batch, positions, clock.GetUtcNow(), ct).ConfigureAwait(false);
        if (items is null || items.Any(item => !item.Verified))
        {
            throw Invalid();
        }
        var ids = items.ToDictionary(item => item.Item.Position,
            item => Identity.For(access.Grant.BatchId, item.Item.Item.ItemKey, access.Grant.PersonId));
        var existing = (await ReportingDb.ReadAsync<KeepRequest>(connection, transaction,
            "SELECT json FROM documents WHERE type='KeepRequest' AND id IN (SELECT value FROM json_each($ids))", ct,
            ("$ids", JsonSerializer.Serialize(ids.Values))).ConfigureAwait(false)).ToDictionary(keep => keep.Id, StringComparer.Ordinal);
        var pending = new List<(StoredChange Change, string? Before)>();
        var results = new List<PublicKeepBulkItem>();
        var created = new List<string>();
        var now = clock.GetUtcNow();
        foreach (var item in items)
        {
            var id = ids[item.Item.Position];
            if (existing.TryGetValue(id, out var previous))
            {
                if (previous.PersonId != access.Grant.PersonId || previous.BatchId != access.Grant.BatchId || previous.ItemKey != item.Item.Item.ItemKey)
                {
                    throw Invalid();
                }
                results.Add(new(item.Item.Position, Status(previous), previous.CreatedAt, true));
                continue;
            }
            var original = batch!.Targets.Single(target => target.ItemKey == item.Item.Item.ItemKey);
            var keep = new KeepRequest
            {
                Id = id,
                BatchId = access.Grant.BatchId,
                ItemKey = item.Item.Item.ItemKey,
                PersonId = access.Grant.PersonId,
                CapturedPersonName = access.Person.Name,
                CapturedItemTitle = item.Item.Item.Title,
                TargetFingerprint = KeepDecisionRules.TargetFingerprint(original),
                Reason = reason,
                CreatedAt = now
            };
            pending.Add((ModelJson.Change(keep), null));
            created.Add(id);
            results.Add(new(item.Item.Position, keep.Status, keep.CreatedAt, false));
        }
        if (created.Count > 0)
        {
            pending.Add((ModelJson.Change(new AuditEntry
            {
                Id = Guid.NewGuid().ToString("N"),
                At = now,
                Actor = "notice-recipient",
                Action = bulk ? "keep-request.bulk-created" : "keep-request.created",
                Detail = JsonSerializer.Serialize(new
                {
                    BatchId = access.Grant.BatchId,
                    access.Grant.Revision,
                    access.Grant.PersonId,
                    Positions = positions,
                    CreatedRequestIds = created,
                    Unchanged = positions.Length - created.Count,
                    Source = "private-notice"
                }, ModelJson.Options)
            }), null));
            await ApplyAsync(connection, transaction, pending, ct).ConfigureAwait(false);
        }
        var finalNow = clock.GetUtcNow();
        if (!NoticeLinkLifetime.Active(access, finalNow) || items.Any(item =>
            !LibraryAccessRules.RequirementsAvailable(access.Person, [item.Item.Item.AuthorizedLibraryIds], finalNow)))
        {
            throw Invalid();
        }
        ct.ThrowIfCancellationRequested();
        transaction.Commit();
        if (created.Count > 0)
        {
            changes?.Committed([nameof(KeepRequest)]);
        }
        return new([.. results], positions.Length, created.Count, positions.Length - created.Count);
    }

    /// <inheritdoc />
    public async Task<KeepRequestRow> DecideAsync(string id, string batchId, KeepDecisionCommand command, CancellationToken ct)
    {
        if (command.Decision is not ("accepted" or "declined") || command.ExpectedVersion < 0 || command.ExpectedPlanRevision < 0)
        {
            throw new ReportingException("Choose an answer with the current request and plan versions.");
        }
        command = command with { Reason = KeepReasons.Normalize(command.Reason, false) };
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        var keep = await ReadAsync<KeepRequest>(connection, transaction, id, ct).ConfigureAwait(false)
            ?? throw new ReportingException("Keep request not found.", 404);
        var batch = await ReadAsync<CleanupBatch>(connection, transaction, batchId, ct).ConfigureAwait(false);
        if (keep.BatchId != batchId || keep.DecisionVersion != command.ExpectedVersion || batch is null || batch.Revision != command.ExpectedPlanRevision)
        {
            throw new ReportingException("This request or plan changed. Refresh the current answer before deciding again.", 409);
        }
        var cancellation = await ReadAsync<CleanupCancellation>(connection, transaction, batch.Id, ct).ConfigureAwait(false);
        if (cancellation?.Revision == batch.Revision)
        {
            batch = batch with { CancellationRequestedAt = cancellation.RequestedAt };
        }
        var owned = keep.DecisionProtectionId is { } protectionId
            ? await ReadAsync<Protection>(connection, transaction, protectionId, ct).ConfigureAwait(false) : null;
        var person = await ReadAsync<Person>(connection, transaction, keep.PersonId, ct).ConfigureAwait(false);
        var blocker = KeepDecisionRules.Blocker(keep, batch, owned, clock.GetUtcNow());
        if (blocker is not null)
        {
            throw new ReportingException(KeepDecisionRules.Message(blocker), 409);
        }
        var target = batch.Targets.Single(target => target.ItemKey == keep.ItemKey);
        var selected = batch with { Targets = [target] };
        var inventory = await ReportingReports.InventoryAsync(connection, transaction, selected, ct, true).ConfigureAwait(false);
        if (!NoticeRecipientReviewProof.Matches(selected, inventory))
        {
            throw new ReportingException("The exact frozen source, library, parent or physical selection changed. Review the plan before deciding this request.", 409);
        }
        if (keep.Status == command.Decision)
        {
            return KeepDecisionRules.Row(keep, batch, person, owned, clock.GetUtcNow(), true);
        }
        if (keep.Status != "pending" && command.Reason?.Length is not (>= 3 and <= 1000))
        {
            throw new ReportingException("Explain this answer change using 3 to 1,000 characters.");
        }
        if (keep.DecisionVersion == int.MaxValue)
        {
            throw new ReportingException("This request needs manual history review before another answer version can be recorded.", 409);
        }
        var next = keep with
        {
            Status = command.Decision,
            DecisionVersion = keep.DecisionVersion + 1,
            DecisionPlanRevision = batch.Revision,
            DecidedAt = clock.GetUtcNow(),
            DecidedBy = command.Actor,
            DecisionReason = command.Reason,
            TargetFingerprint = keep.TargetFingerprint ?? KeepDecisionRules.TargetFingerprint(target)
        };
        var pending = new List<(StoredChange Change, string? Before)>();
        string? removedRule = null;
        Protection? nextRule = null;
        if (command.Decision == "accepted")
        {
            var ruleId = Identity.For("keep-decision", keep.Id, next.DecisionVersion.ToString(CultureInfo.InvariantCulture));
            if (await ReadAsync<Protection>(connection, transaction, ruleId, ct).ConfigureAwait(false) is not null)
            {
                throw new ReportingException("An independent preservation rule already uses this decision key. Review preservation rules before changing this answer.", 409);
            }
            nextRule = new Protection { Id = ruleId, KeepRequestId = keep.Id, ItemKey = keep.ItemKey, Name = "Accepted keep request", CreatedBy = command.Actor };
            next.DecisionProtectionId = ruleId;
            next.DecisionProtectionFingerprint = KeepDecisionRules.ProtectionFingerprint(nextRule);
            pending.Add((ModelJson.Change(nextRule), null));
        }
        else
        {
            if (keep.Status == "accepted" && owned is not null)
            {
                // Blocker already proved the complete ownership snapshot; never delete by title or human label.
                pending.Add((new(nameof(Protection), owned.Id, null), ModelJson.Change(owned).Json));
                removedRule = owned.Id;
            }
            next.DecisionProtectionId = null;
            next.DecisionProtectionFingerprint = null;
        }
        pending.Add((ModelJson.Change(next), ModelJson.Change(keep).Json));
        pending.Add((ModelJson.Change(new AuditEntry
        {
            Id = Guid.NewGuid().ToString("N"),
            At = next.DecidedAt!.Value,
            Actor = command.Actor,
            Action = keep.Status == "pending" ? "keep-request." + next.Status : "keep-request.decision-changed",
            Detail = JsonSerializer.Serialize(new
            {
                KeepRequestId = keep.Id,
                keep.BatchId,
                PlanRevision = batch.Revision,
                keep.ItemKey,
                Previous = keep.Status,
                Current = next.Status,
                PreviousVersion = keep.DecisionVersion,
                Version = next.DecisionVersion,
                Reason = command.Reason,
                AddedProtectionId = nextRule?.Id,
                RemovedProtectionId = removedRule
            }, ModelJson.Options)
        }), null));
        await ApplyAsync(connection, transaction, pending, ct).ConfigureAwait(false);
        blocker = KeepDecisionRules.Blocker(keep, batch, owned, clock.GetUtcNow());
        if (blocker is not null)
        {
            throw new ReportingException(KeepDecisionRules.Message(blocker), 409);
        }
        ct.ThrowIfCancellationRequested();
        transaction.Commit();
        changes?.Committed([nameof(KeepRequest), nameof(Protection)]);
        return KeepDecisionRules.Row(next, batch, person, nextRule, clock.GetUtcNow(), true);
    }

    /// <inheritdoc />
    public Task<CursorPage<KeepRequestRow>> ListAsync(ListingRequest request, string? personId, bool administrator, CancellationToken ct) =>
        new SqliteKeepRequestListing(path, clock).ListAsync(request, personId, administrator, ct);

    private async Task<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWrite, DefaultTimeout = 30 }.ToString());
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

    private static async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, List<(StoredChange Change, string? Before)> pending, CancellationToken ct)
    {
        var projection = new ReportingChanges();
        foreach (var item in pending)
        {
            projection.Add(item.Change, item.Before);
            await SqliteReportingStore.WriteDocumentAsync(connection, transaction, item.Change, ct).ConfigureAwait(false);
        }
        await new ReportingProjection(connection, transaction).ApplyAsync(projection, ct).ConfigureAwait(false);
    }

    private static async Task<T?> ReadAsync<T>(SqliteConnection connection, SqliteTransaction transaction, string id, CancellationToken ct) where T : Entity =>
        (await ReportingDb.ReadAsync<T>(connection, transaction, "SELECT json FROM documents WHERE type=$type AND id=$id", ct,
            ("$type", typeof(T).Name), ("$id", id)).ConfigureAwait(false)).SingleOrDefault();

    private static string Status(KeepRequest keep) => keep.Status is "pending" or "accepted" or "declined" ? keep.Status : "reviewRequired";
    private static ReportingException Invalid() => new("This keep-request selection is invalid, unavailable or has expired. Reopen the original notice email and review the selection.", 404);
}
