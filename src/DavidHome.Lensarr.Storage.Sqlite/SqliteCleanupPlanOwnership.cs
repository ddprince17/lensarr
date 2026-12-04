using System.Text.Json;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>Short indexed ownership checks and SQLite-writer-serialized draft claims.</summary>
/// <param name="path">The application-owned SQLite database.</param>
/// <param name="clock">Authoritative current policy evaluation time.</param>
public sealed class SqliteCleanupPlanOwnership(string path, TimeProvider? clock = null) : ICleanupPlanOwnership
{
    internal const string ConflictsSql = """
        WITH selected AS MATERIALIZED(SELECT value FROM json_each($scopes)), matches AS (
          SELECT json_extract(s.value,'$.item') item,o.batch,o.name
          FROM selected s JOIN cleanup_plan_scopes o
            ON o.root IN (SELECT value FROM json_each(s.value,'$.roots'))
          WHERE (o.libraries='[]' OR json_array_length(s.value,'$.libraries')=0 OR EXISTS(SELECT 1 FROM json_each(o.libraries) library
            WHERE library.value IN (SELECT value FROM json_each(s.value,'$.libraries'))))
            AND (json_extract(s.value,'$.season') IS NULL OR o.season IS NULL
            OR o.season=json_extract(s.value,'$.season') AND
              (json_extract(s.value,'$.episode') IS NULL OR o.episode IS NULL OR o.episode=json_extract(s.value,'$.episode')))
          UNION
          SELECT json_extract(s.value,'$.item'),r.batch,o.name FROM selected s,json_each(s.value,'$.resources') resource
          JOIN cleanup_plan_resources r ON r.kind=json_extract(resource.value,'$.kind') AND r.key=json_extract(resource.value,'$.key')
          JOIN cleanup_plan_scopes o ON o.batch=r.batch AND o.item=r.item
          UNION
          SELECT json_extract(s.value,'$.item'),other.batch,o.name FROM selected s
            JOIN cleanup_plan_resources owned ON owned.batch=$exclude AND owned.item=json_extract(s.value,'$.item')
            JOIN cleanup_plan_resources other ON other.kind=owned.kind AND other.key=owned.key AND other.batch<>$exclude
            JOIN cleanup_plan_scopes o ON o.batch=other.batch AND o.item=other.item
        ), counts AS(SELECT item,min(batch) batch,count(DISTINCT batch) count FROM matches WHERE $exclude IS NULL OR batch<>$exclude GROUP BY item)
        SELECT c.item,c.batch,min(m.name),c.count FROM counts c JOIN matches m ON m.item=c.item AND m.batch=c.batch
        GROUP BY c.item,c.batch,c.count ORDER BY c.item
        """;

    /// <inheritdoc />
    public async Task<CleanupPlanConflict[]> CheckAsync(CatalogTitle[] scopes, CancellationToken ct, CleanupBatch? currentPlan = null)
    {
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        return await CheckAsync(connection, transaction, scopes, ct, currentPlan).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task CreateAsync(CleanupBatch batch, CatalogTitle[] scopes, string actor, CancellationToken ct)
    {
        if (batch.Status != BatchStatus.Draft || scopes.Length < 1 || batch.Targets.Count != scopes.Length ||
            scopes.Any(scope => !batch.Targets.Any(target => target.ItemKey == scope.Key && target.Fingerprint == scope.Fingerprint)))
        {
            throw new ReportingException("The proposed selection changed. Refresh the preview before creating a draft.", 409);
        }
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        using var writerWait = ReportingActivity.Source.StartActivity("cleanup.draft.writer-wait");
        await using var transaction = connection.BeginTransaction();
        writerWait?.Stop();
        using var writerActivity = ReportingActivity.Source.StartActivity("cleanup.draft.writer");
        using var ownershipActivity = ReportingActivity.Source.StartActivity("cleanup.draft.ownership");
        var conflicts = await CheckAsync(connection, transaction, scopes, ct).ConfigureAwait(false);
        ownershipActivity?.Dispose();
        if (conflicts.Length > 0)
        {
            throw new ReportingException(conflicts.Any(conflict => !conflict.IndexReady)
                ? "Existing plan ownership is still being indexed. Refresh before creating a draft."
                : "Some selected scopes already belong to an active plan. Review the owning plans before creating a draft.", 409)
            { CleanupPlans = conflicts };
        }
        using var proofActivity = ReportingActivity.Source.StartActivity("cleanup.draft.proof");
        var current = await ReportingCleanupReview.ReadAsync(connection, transaction, batch, (clock ?? TimeProvider.System).GetUtcNow(), ct).ConfigureAwait(false);
        proofActivity?.Dispose();
        if (current.Length != scopes.Length || current.Any(candidate => !candidate.Eligible ||
            !scopes.Any(scope => scope.Key == candidate.Metrics.Item.Key && scope.Fingerprint == candidate.Metrics.Item.Fingerprint)))
        {
            throw new ReportingException("The selected inventory or current safeguards changed. Refresh the preview; no draft was created.", 409);
        }
        await PersistAsync(connection, transaction, batch, current, actor, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<CleanupBatch> CreateDraftAsync(CleanupBatch draft, IReadOnlyDictionary<string, string>? expectedScopes, CancellationToken ct)
    {
        CleanupService.Validate(draft.Policy);
        var keys = draft.Targets.Select(target => target.ItemKey).ToArray();
        if (draft.Status != BatchStatus.Draft || draft.Revision != 1 || keys.Length == 0 || keys.Any(string.IsNullOrWhiteSpace) || keys.Distinct().Count() != keys.Length)
        {
            throw new ReportingException("Choose distinct exact scopes for a new draft.");
        }
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        using var writerWait = ReportingActivity.Source.StartActivity("cleanup.draft.writer-wait");
        await using var transaction = BeginDraftTransaction(connection);
        writerWait?.Dispose();
        using var writer = ReportingActivity.Source.StartActivity("cleanup.draft.writer");
        using var proof = ReportingActivity.Source.StartActivity("cleanup.draft.proof");
        var current = await ReportingCleanupReview.ReadAsync(connection, transaction, draft,
            (clock ?? TimeProvider.System).GetUtcNow(), ct, verifyFingerprint: false).ConfigureAwait(false);
        proof?.Dispose();
        var scopes = current.Select(candidate => candidate.Metrics.Item).ToArray();
        if (current.Length != draft.Targets.Count || expectedScopes is not null && scopes.Any(scope =>
            !expectedScopes.TryGetValue(scope.Key, out var expected) || expected != scope.Fingerprint))
        {
            throw new ReportingException("The selected inventory changed. Review the selection again; no new children were added to a plan.", 409);
        }
        using var ownership = ReportingActivity.Source.StartActivity("cleanup.draft.ownership");
        var conflicts = await CheckAsync(connection, transaction, scopes, ct).ConfigureAwait(false);
        ownership?.Dispose();
        if (conflicts.Length > 0)
        {
            throw new ReportingException("Selected scopes are already planned or ownership is still being indexed. Refresh the preview.", 409)
            { CleanupPlans = conflicts };
        }
        if (current.Any(candidate => !candidate.Eligible))
        {
            throw new ReportingException("Some selected items are protected or ineligible. Refresh the preview.", 409);
        }
        var defaults = (await ReportingDb.ReadAsync<AppSettings>(connection, transaction,
            "SELECT json FROM documents WHERE type='AppSettings' AND id='settings'", ct).ConfigureAwait(false)).SingleOrDefault() ?? new();
        draft.NoticeDays = defaults.NoticeDays;
        draft.RequireNotices = defaults.RequireNotices;
        var selected = current.ToDictionary(candidate => candidate.Metrics.Item.Key, StringComparer.Ordinal);
        draft.Targets = keys.Select(key => Capture(selected[key])).ToList();
        await PersistAsync(connection, transaction, draft, current, draft.CreatedBy, ct).ConfigureAwait(false);
        return draft;
    }

    /// <inheritdoc />
    public async Task CommitNoticePreparationAsync(CleanupBatch draft, CleanupBatch prepared, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        using var wait = ReportingActivity.Source.StartActivity("cleanup.notices.writer-wait");
        await using var transaction = connection.BeginTransaction();
        wait?.Stop();
        using var writer = ReportingActivity.Source.StartActivity("cleanup.notices.writer");
        await using var prior = ReportingDb.Command(connection, transaction,
            "SELECT json FROM documents WHERE type='CleanupBatch' AND id=$id AND NOT EXISTS " +
            "(SELECT 1 FROM documents WHERE type='CleanupCancellation' AND id=$id AND json_extract(json,'$.revision')=$revision)",
            ("$id", draft.Id), ("$revision", draft.Revision));
        var before = await prior.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
        if (draft.Status != BatchStatus.Draft || before != ModelJson.Change(draft).Json)
        {
            throw new ReportingException("The draft changed. Reopen the notice setup.", 409);
        }
        using var proof = ReportingActivity.Source.StartActivity("cleanup.notices.proof");
        var current = await ReportingCleanupReview.ReadAsync(connection, transaction, draft,
            (clock ?? TimeProvider.System).GetUtcNow(), ct).ConfigureAwait(false);
        if (current.Length != draft.Targets.Count || current.Any(candidate => !candidate.Eligible) ||
            (await CheckAsync(connection, transaction, current.Select(candidate => candidate.Metrics.Item).ToArray(), ct, draft).ConfigureAwait(false)).Length != 0)
        {
            throw new ReportingException("The draft changed or contains an ineligible title. Refresh candidates and create a new draft.", 409);
        }
        proof?.Stop();
        var changes = new ReportingChanges();
        var batchChange = ModelJson.Change(prepared);
        changes.Add(batchChange, before);
        await SqliteReportingStore.WriteDocumentAsync(connection, transaction, batchChange, ct).ConfigureAwait(false);
        var actions = prepared.Status == BatchStatus.Waiting ? new[] { "batch.notices.prepared", "batch.wait.started" } : ["batch.notices.prepared"];
        foreach (var action in actions)
        {
            var audit = ModelJson.Change(new AuditEntry
            {
                At = (clock ?? TimeProvider.System).GetUtcNow(),
                Actor = prepared.NoticesStartedBy ?? throw new InvalidOperationException("Notice preparation requires an actor."),
                Action = action,
                Detail = draft.Id
            });
            changes.Add(audit, null);
            await SqliteReportingStore.WriteDocumentAsync(connection, transaction, audit, ct, insertOnly: true).ConfigureAwait(false);
        }
        using var projection = ReportingActivity.Source.StartActivity("cleanup.notices.projection");
        await new ReportingProjection(connection, transaction).ApplyAsync(changes, ct).ConfigureAwait(false);
        projection?.Stop();
        ct.ThrowIfCancellationRequested();
        transaction.Commit();
    }

    private static CleanupTarget Capture(CleanupCandidate candidate)
    {
        var scope = candidate.Metrics.Item;
        return new CleanupTarget
        {
            ItemKey = scope.Key,
            ParentTitleKey = scope.ParentTitleKey,
            LibraryIds = scope.LibraryIds,
            ScopeKind = scope.ScopeKind,
            SeasonNumber = scope.SeasonNumber,
            EpisodeNumber = scope.EpisodeNumber,
            EpisodeSourceItemIds = [.. scope.Leaves.Where(leaf => leaf.Kind == MediaKind.Episode).Select(leaf => leaf.Id).Order()],
            EpisodeLabels = [.. scope.Leaves.Where(leaf => leaf.Kind == MediaKind.Episode).OrderBy(leaf => leaf.SeasonNumber).ThenBy(leaf => leaf.EpisodeNumber).Select(leaf => CleanupScopes.Label(leaf)).Distinct()],
            Title = scope.Title,
            Fingerprint = scope.Fingerprint,
            SourceItemIds = [.. scope.Sources.Select(source => source.Id)],
            AssetKeys = scope.AssetKeys,
            EstimatedBytes = scope.EstimatedBytes,
            Reason = candidate.Metrics.LastPlayedAt is DateTimeOffset played ? "Last played " + played.ToString("yyyy-MM-dd") : "No recorded plays in imported history"
        };
    }

    private static async Task PersistAsync(SqliteConnection connection, SqliteTransaction transaction, CleanupBatch batch,
        CleanupCandidate[] current, string actor, CancellationToken ct)
    {
        using var persistActivity = ReportingActivity.Source.StartActivity("cleanup.draft.persist");
        var audit = new AuditEntry { At = batch.CreatedAt, Actor = actor, Action = "batch.created", Detail = batch.Id };
        var changes = new ReportingChanges();
        foreach (var change in new[] { ModelJson.Change(batch), ModelJson.Change(audit) })
        {
            changes.Add(change, null);
            await SqliteReportingStore.WriteDocumentAsync(connection, transaction, change, ct, insertOnly: true).ConfigureAwait(false);
        }
        using var projectionActivity = ReportingActivity.Source.StartActivity("cleanup.draft.projection");
        await new ReportingProjection(connection, transaction).ApplyAsync(changes, ct).ConfigureAwait(false);
        projectionActivity?.Dispose();
        await RetainReferencesAsync(connection, transaction, current.SelectMany(candidate => candidate.Metrics.Item.FileReferenceKeys.Select(key =>
            (Batch: batch.Id, Item: candidate.Metrics.Item.Key, Key: key))), ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        transaction.Commit();
    }

    /// <inheritdoc />
    public async Task<CursorPage<CleanupPlanOwner>> OwnersAsync(string itemKey, ListingRequest request, CancellationToken ct, string[]? libraryIds = null)
    {
        if (string.IsNullOrWhiteSpace(itemKey) || itemKey.Length > 300)
        {
            throw new ReportingException("Choose one exact catalog scope.");
        }
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        await using var ready = ReportingDb.Command(connection, transaction, "SELECT ready FROM cleanup_plan_index WHERE id=1 AND version=1");
        if (Convert.ToInt32(await ready.ExecuteScalarAsync(ct).ConfigureAwait(false) ?? 0) != 1)
        {
            throw new ReportingException("Existing plan ownership is still being indexed.", 409);
        }
        var revision = await ReportingTvCatalog.RevisionAsync(connection, transaction, ct).ConfigureAwait(false);
        var librariesJson = JsonSerializer.Serialize((libraryIds ?? []).Distinct().Order().ToArray());
        var cursor = ReportingTvCursor.Create(request, "cleanup-owners:" + itemKey + ":" + librariesJson, [new("batch")], revision);
        await using var command = ReportingDb.Command(connection, transaction, "", ("$keys", JsonSerializer.Serialize(new[] { itemKey })), ("$libraries", librariesJson));
        command.CommandText = ReportingCleanupOwnership.Matches + """
            , owners AS(SELECT m.batch,min(m.name) name,max(o.revision) revision FROM matches m
              JOIN cleanup_plan_scopes o ON o.batch=m.batch GROUP BY m.batch)
            SELECT batch,name,revision FROM owners WHERE
            """ + " " + cursor.Predicate(command) + " ORDER BY batch LIMIT $limit";
        command.Parameters.AddWithValue("$limit", request.PageSize + 1);
        var rows = new List<CleanupPlanOwner>();
        string? next = null;
        var more = false;
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            if (rows.Count == request.PageSize)
            {
                more = true;
                break;
            }
            rows.Add(new(reader.GetString(0), reader.GetString(1), reader.GetInt32(2)));
            next = cursor.Encode([reader.GetString(0)]);
        }
        return new([.. rows], more, more ? ReportingTvCursor.Encode(next, revision) : null, request.PageSize);
    }

    /// <inheritdoc />
    public async Task<bool> CatchUpAsync(int limit, CancellationToken ct)
    {
        if (limit is < 1 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(limit));
        }
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        await using var metadata = ReportingDb.Command(connection, transaction, "SELECT after_id,high_id,ready FROM cleanup_plan_index WHERE id=1 AND version=1");
        string after;
        string high;
        await using (var reader = await metadata.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                throw new ReportingException("Ownership index preparation metadata is unavailable.", 409);
            }
            if (reader.GetBoolean(2))
            {
                return true;
            }
            after = reader.GetString(0);
            high = reader.GetString(1);
        }
        var ids = await ReportingDb.KeysAsync(connection, transaction, """
            SELECT id FROM documents WHERE type='CleanupBatch' AND id>$after AND id<=$high ORDER BY id LIMIT $limit
            """, ct, ("$after", after), ("$high", high), ("$limit", limit)).ConfigureAwait(false);
        foreach (var id in ids)
        {
            await ReportingDb.ExecuteAsync(connection, transaction, CleanupOwnershipSchema.Refresh("$id"), ct, ("$id", id)).ConfigureAwait(false);
        }
        await RetainSourceReferencesAsync(connection, transaction, ids, ct).ConfigureAwait(false);
        var ready = ids.Length < limit;
        if (ready)
        {
            // Activate the new safety rule once; old snapshots did not capture complete ownership evidence.
            await ReportingDb.ExecuteAsync(connection, transaction, "UPDATE cleanup_review_evidence SET generation=generation+1 WHERE id=1", ct).ConfigureAwait(false);
        }
        await ReportingDb.ExecuteAsync(connection, transaction,
            "UPDATE cleanup_plan_index SET after_id=$after,ready=$ready WHERE id=1", ct,
            ("$after", ids.LastOrDefault() ?? after), ("$ready", ready ? 1 : 0)).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        transaction.Commit();
        return ready;
    }

    internal static async Task<CleanupPlanConflict[]> CheckAsync(SqliteConnection connection, SqliteTransaction transaction, CatalogTitle[] scopes, CancellationToken ct, CleanupBatch? currentPlan = null)
    {
        if (scopes.Length < 1)
        {
            throw new ReportingException("Select at least one explicit scope.");
        }
        await using var readiness = ReportingDb.Command(connection, transaction, "SELECT ready FROM cleanup_plan_index WHERE id=1 AND version=1");
        if (Convert.ToInt32(await readiness.ExecuteScalarAsync(ct).ConfigureAwait(false) ?? 0) != 1)
        {
            return scopes.Select(scope => new CleanupPlanConflict(scope.Key, null, null, 0, false)).ToArray();
        }
        var excludeBatchId = await ReportingCleanupOwnership.CurrentPlanAsync(connection, transaction, currentPlan, ct).ConfigureAwait(false);
        var rows = scopes.Select(scope => new
        {
            item = scope.Key,
            roots = scope.Aliases.Select(CleanupScopes.ParentKey).Append(CleanupScopes.ParentKey(scope.Key)).Distinct(),
            season = scope.SeasonNumber,
            episode = scope.EpisodeNumber,
            libraries = scope.LibraryIds,
            resources = scope.Sources.Concat(scope.Leaves).Select(source => new { kind = "source", key = source.Id })
                .Concat(scope.AssetKeys.Concat(scope.FileReferenceKeys).Select(key => new { kind = "file", key })).Distinct()
        });
        await using var command = ReportingDb.Command(connection, transaction, ConflictsSql, ("$scopes", JsonSerializer.Serialize(rows)), ("$exclude", excludeBatchId));
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var conflicts = new List<CleanupPlanConflict>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            conflicts.Add(new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(3), true));
        }
        return [.. conflicts];
    }

    private static async Task RetainSourceReferencesAsync(SqliteConnection connection, SqliteTransaction transaction, string[] batchIds, CancellationToken ct)
    {
        if (batchIds.Length == 0)
        {
            return;
        }
        var json = JsonSerializer.Serialize(batchIds);
        var sources = await ReportingDb.ReadAsync<SourceItem>(connection, transaction, """
            SELECT json FROM documents WHERE type='SourceItem' AND id IN(
              SELECT key FROM cleanup_plan_resources WHERE kind='source' AND batch IN (SELECT value FROM json_each($batches)))
            """, ct, ("$batches", json)).ConfigureAwait(false);
        var map = sources.ToDictionary(source => source.Id);
        var references = new List<(string Batch, string Item, string Key)>();
        await using (var command = ReportingDb.Command(connection, transaction,
            "SELECT batch,item,key FROM cleanup_plan_resources WHERE kind='source' AND batch IN (SELECT value FROM json_each($batches))", ("$batches", json)))
        {
            await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    if (map.TryGetValue(reader.GetString(2), out var source))
                    {
                        references.AddRange(source.Files.Select(file =>
                            (reader.GetString(0), reader.GetString(1), AssetIdentity.SourceReference(source.ConnectionId, file.Path))));
                    }
                }
            }
        }
        await RetainReferencesAsync(connection, transaction, references, ct).ConfigureAwait(false);
    }

    private static Task RetainReferencesAsync(SqliteConnection connection, SqliteTransaction transaction,
        IEnumerable<(string Batch, string Item, string Key)> references, CancellationToken ct) =>
        ReportingDb.ExecuteAsync(connection, transaction, """
            INSERT INTO cleanup_plan_resources(kind,key,batch,item)
            SELECT DISTINCT 'file',json_extract(value,'$.key'),json_extract(value,'$.batch'),json_extract(value,'$.item')
              FROM json_each($references) reference WHERE NOT EXISTS(SELECT 1 FROM cleanup_plan_resources existing
                WHERE existing.kind='file' AND existing.key=json_extract(reference.value,'$.key')
                  AND existing.batch=json_extract(reference.value,'$.batch') AND existing.item=json_extract(reference.value,'$.item'))
            """, ct, ("$references", JsonSerializer.Serialize(references.Distinct().Select(reference => new
        {
            batch = reference.Batch,
            item = reference.Item,
            key = reference.Key
        }))));

    private static SqliteTransaction BeginDraftTransaction(SqliteConnection connection)
    {
        try
        {
            return connection.BeginTransaction();
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode is 5 or 6)
        {
            // Acquisition failed before proof reads or writes. Do not classify later failures as safe to retry.
            throw new ReportingException("Library data is being saved. No draft was created. Your selection is preserved; try Create draft again after sync finishes.",
                503, exception);
        }
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWrite, DefaultTimeout = 1 }.ToString());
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
}
