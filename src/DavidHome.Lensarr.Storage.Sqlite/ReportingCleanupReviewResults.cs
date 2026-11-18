using System.Text.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>Immutable normalized review results; mutations remain inside the caller's short writer transaction.</summary>
internal static class ReportingCleanupReviewResults
{
    internal static async Task<bool> CompleteAsync(SqliteConnection connection, SqliteTransaction transaction, CleanupReviewJob job,
        CleanupReviewEvidence evidence, CleanupExecutionReview review, DateTimeOffset now, TimeProvider clock, CancellationToken ct)
    {
        if (review.BatchId != job.BatchId || review.BatchRevision != job.Revision || evidence.Batch.Id != job.BatchId ||
            evidence.Batch.Revision != job.Revision || review.Items.Length != evidence.Batch.Targets.Count ||
            review.Items.Select(item => item.ItemKey).Distinct(StringComparer.Ordinal).Count() != review.Items.Length ||
            !review.Items.Select(item => item.ItemKey).ToHashSet(StringComparer.Ordinal).SetEquals(evidence.Batch.Targets.Select(target => target.ItemKey)))
        {
            throw new ReportingException("Preparation does not match the complete frozen plan. Prepare a fresh review.", 409);
        }
        if (review.Items.Any(item =>
        {
            var target = evidence.Batch.Targets.Single(target => target.ItemKey == item.ItemKey);
            return item.Title != target.Title || item.ScopeKind != target.ScopeKind || !item.EpisodeLabels.SequenceEqual(target.EpisodeLabels);
        }))
        {
            throw new ReportingException("Prepared display membership does not match the frozen selection.", 409);
        }
        foreach (var item in review.Items.Where(item => item.Eligible))
        {
            var candidate = evidence.Candidates.SingleOrDefault(candidate => candidate.Metrics.Item.Key == item.ItemKey);
            var target = evidence.Batch.Targets.Single(target => target.ItemKey == item.ItemKey);
            if (candidate is null || !candidate.Eligible || item.Fingerprint != candidate.Metrics.Item.Fingerprint || item.Fingerprint != target.Fingerprint)
            {
                throw new ReportingException("A prepared item no longer matches the verified frozen selection.", 409);
            }
        }
        var commitNow = CurrentTime(clock, now);
        if (evidence.ValidUntil <= commitNow || !await OwnedAsync(connection, transaction, job, evidence.Generation, commitNow, ct).ConfigureAwait(false))
        {
            return false;
        }
        var provisional = !job.ForReady || evidence.Batch.Status != BatchStatus.Ready || evidence.Batch.DeleteAfter > commitNow;
        var hash = Stamp(review.Items);
        var json = JsonSerializer.Serialize(review.Items, ModelJson.Options);
        await ReportingDb.ExecuteAsync(connection, transaction, """
            INSERT INTO cleanup_review_results(id,batch,revision,generation,evidence_generation,checked_at,expires_at,valid_until,
              provisional,manifest_hash,total_count,eligible_count)
            VALUES($id,$batch,$revision,$generation,$evidence,$checked,$until,$until,$provisional,$hash,$total,$eligible);
            INSERT INTO cleanup_review_items(review,position,item_key,json)
            SELECT $id,i.key,json_extract(i.value,'$.itemKey'),
              json_set(json_remove(i.value,'$.actions','$.episodeLabels'),'$.position',i.key,
                '$.actionCount',json_array_length(i.value,'$.actions'),'$.episodeCount',json_array_length(i.value,'$.episodeLabels'))
            FROM json_each($items) i;
            INSERT INTO cleanup_review_actions(review,item_position,position,json)
            SELECT $id,i.key,a.key,
              json_set(json_remove(a.value,'$.files','$.affectedSourceItemIds','$.episodeMonitoring.episodeIds','$.episodeMonitoring.sourceItemIds'),
                '$.position',a.key,'$.fileCount',json_array_length(a.value,'$.files'),
                '$.affectedSourceCount',json_array_length(a.value,'$.affectedSourceItemIds'),
                '$.monitoringEpisodeCount',coalesce(json_array_length(a.value,'$.episodeMonitoring.episodeIds'),0))
            FROM json_each($items) i,json_each(i.value,'$.actions') a;
            INSERT INTO cleanup_review_files(review,item_position,action_position,position,json)
            SELECT $id,i.key,a.key,f.key,f.value FROM json_each($items) i,json_each(i.value,'$.actions') a,json_each(a.value,'$.files') f;
            INSERT INTO cleanup_review_episode_labels(review,item_position,position,label)
            SELECT $id,i.key,e.key,e.value FROM json_each($items) i,json_each(i.value,'$.episodeLabels') e;
            INSERT INTO cleanup_review_action_members(review,item_position,action_position,kind,position,json)
            SELECT $id,i.key,a.key,'affected',m.key,json_quote(m.value)
              FROM json_each($items) i,json_each(i.value,'$.actions') a,json_each(a.value,'$.affectedSourceItemIds') m
            UNION ALL SELECT $id,i.key,a.key,'monitoringSource',m.key,json_quote(m.value)
              FROM json_each($items) i,json_each(i.value,'$.actions') a,json_each(a.value,'$.episodeMonitoring.sourceItemIds') m
            UNION ALL SELECT $id,i.key,a.key,'monitoringEpisode',m.key,json(m.value)
              FROM json_each($items) i,json_each(i.value,'$.actions') a,json_each(a.value,'$.episodeMonitoring.episodeIds') m;
            """, ct, ("$id", review.Id), ("$batch", job.BatchId), ("$revision", job.Revision), ("$generation", job.Generation),
            ("$evidence", evidence.Generation), ("$checked", ReportingDb.Date(evidence.CheckedAt)), ("$until", ReportingDb.Date(evidence.ValidUntil)),
            ("$provisional", provisional ? 1 : 0), ("$hash", hash), ("$total", review.Items.Length),
            ("$eligible", review.Items.Count(item => item.Eligible)), ("$items", json)).ConfigureAwait(false);
        commitNow = CurrentTime(clock, now);
        if (evidence.ValidUntil <= commitNow || !await OwnedAsync(connection, transaction, job, evidence.Generation, commitNow, ct).ConfigureAwait(false))
        {
            return false;
        }
        await ReportingDb.ExecuteAsync(connection, transaction,
            "UPDATE cleanup_review_jobs SET status=$status,phase=$phase,owner=NULL,lease_until=NULL,eligible_at=$due,error=NULL " +
            "WHERE batch=$batch AND generation=$generation AND owner=$owner", ct,
            ("$status", provisional ? "awaitingReady" : "current"), ("$phase", provisional ? "waitingReady" : "complete"),
            ("$due", provisional ? ReportingDb.Date(job.Deadline) : ReportingDb.Date(commitNow)), ("$batch", job.BatchId),
            ("$generation", job.Generation), ("$owner", job.Owner)).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return true;
    }

    internal static async Task<CleanupReviewPage<T>> PageAsync<T>(SqliteConnection connection, SqliteTransaction transaction,
        string batchId, int revision, long generation, string table, int? itemPosition, int? actionPosition, ListingRequest request,
        DateTimeOffset now, CleanupReviewStatus status, CancellationToken ct)
    {
        if (revision < 0 || generation < 1 || itemPosition < 0 || actionPosition < 0)
        {
            throw new ReportingException("Choose a current captured review page.");
        }
        if (status.BatchRevision != revision)
        {
            throw new ReportingException("The plan revision changed. Refresh the plan before continuing this review.", 409);
        }
        await using var header = ReportingDb.Command(connection, transaction,
            "SELECT id,total_count,eligible_count FROM cleanup_review_results WHERE batch=$batch AND revision=$revision AND generation=$generation",
            ("$batch", batchId), ("$revision", revision), ("$generation", generation));
        string id;
        int total;
        int eligible;
        await using (var reader = await header.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                throw new ReportingException("This review generation is unavailable. Refresh checks.", 409);
            }
            id = reader.GetString(0);
            total = reader.GetInt32(1);
            eligible = reader.GetInt32(2);
        }
        if (itemPosition is { } item)
        {
            var parentTable = actionPosition is null ? "cleanup_review_items" : "cleanup_review_actions";
            var collection = actionPosition is not null ? "fileCount" : table == "cleanup_review_episode_labels" ? "episodeCount" : "actionCount";
            await using var count = ReportingDb.Command(connection, transaction,
                "SELECT json_extract(json,'$." + collection + "') FROM " + parentTable + " WHERE review=$id AND " +
                (actionPosition is null ? "position=$item" : "item_position=$item AND position=$action"),
                ("$id", id), ("$item", item), ("$action", actionPosition));
            var value = await count.ExecuteScalarAsync(ct).ConfigureAwait(false);
            if (value is null)
            {
                throw new ReportingException("Captured review row not found.", 404);
            }
            total = Convert.ToInt32(value);
        }
        var cursor = new ListingCursor(request, $"cleanup-review:{batchId}:{revision}:{generation}:{table}:{itemPosition}:{actionPosition}", [new("position")], now);
        var column = table == "cleanup_review_episode_labels" ? "json_quote(label)" : "json";
        await using var page = ReportingDb.Command(connection, transaction, "", ("$id", id), ("$item", itemPosition), ("$action", actionPosition));
        page.CommandText = "SELECT position," + column + " FROM " + table + " WHERE review=$id" +
            (itemPosition is null ? "" : " AND item_position=$item") + (actionPosition is null ? "" : " AND action_position=$action") +
            " AND " + cursor.Predicate(page) + " ORDER BY position LIMIT $limit";
        page.Parameters.AddWithValue("$limit", request.PageSize + 1);
        var rows = new List<T>();
        var hasMore = false;
        string? next = null;
        await using (var reader = await page.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                if (rows.Count == request.PageSize)
                {
                    hasMore = true;
                    break;
                }
                rows.Add(JsonSerializer.Deserialize<T>(reader.GetString(1), ModelJson.Options)!);
                next = cursor.Encode([reader.GetInt32(0)]);
            }
        }
        var stale = status.Stale || status.RequestedGeneration != generation || status.CompletedGeneration != generation;
        return new([.. rows], hasMore, hasMore ? next : null, request.PageSize, total, eligible, generation, revision, stale);
    }

    internal static async Task<CleanupExecutionReview> ManifestAsync(SqliteConnection connection, SqliteTransaction transaction,
        string batchId, string id, int revision, bool requireConsumed, CancellationToken ct)
    {
        await using var header = ReportingDb.Command(connection, transaction,
            "SELECT checked_at,expires_at,consumed_at,manifest_hash,total_count FROM cleanup_review_results WHERE id=$id AND batch=$batch AND revision=$revision",
            ("$id", id), ("$batch", batchId), ("$revision", revision));
        DateTimeOffset checkedAt;
        DateTimeOffset expiresAt;
        DateTimeOffset? consumedAt;
        string stamp;
        int count;
        await using (var reader = await header.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(ct).ConfigureAwait(false) || requireConsumed && reader.IsDBNull(2))
            {
                throw new ReportingException("A fresh prepared review and explicit confirmation are required.", 409);
            }
            checkedAt = ReportingDb.Date(reader[0])!.Value;
            expiresAt = ReportingDb.Date(reader[1])!.Value;
            consumedAt = ReportingDb.Date(reader[2]);
            stamp = reader.GetString(3);
            count = reader.GetInt32(4);
        }
        var items = await ReportingDb.ReadAsync<CleanupReviewItem>(connection, transaction,
            "SELECT json FROM cleanup_review_items WHERE review=$id ORDER BY position", ct, ("$id", id)).ConfigureAwait(false);
        var actions = new Dictionary<int, List<CleanupAction>>();
        await using (var command = ReportingDb.Command(connection, transaction,
            "SELECT item_position,json FROM cleanup_review_actions WHERE review=$id ORDER BY item_position,position", ("$id", id)))
        {
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var item = reader.GetInt32(0);
                if (!actions.TryGetValue(item, out var list))
                {
                    list = [];
                    actions.Add(item, list);
                }
                list.Add(JsonSerializer.Deserialize<CleanupAction>(reader.GetString(1), ModelJson.Options)!);
            }
        }
        var files = new Dictionary<(int Item, int Action), List<MediaFile>>();
        await using (var command = ReportingDb.Command(connection, transaction,
            "SELECT item_position,action_position,json FROM cleanup_review_files WHERE review=$id ORDER BY item_position,action_position,position", ("$id", id)))
        {
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var key = (reader.GetInt32(0), reader.GetInt32(1));
                if (!files.TryGetValue(key, out var list))
                {
                    list = [];
                    files.Add(key, list);
                }
                list.Add(JsonSerializer.Deserialize<MediaFile>(reader.GetString(2), ModelJson.Options)!);
            }
        }
        var members = new Dictionary<(int Item, int Action, string Kind), List<string>>();
        await using (var command = ReportingDb.Command(connection, transaction,
            "SELECT item_position,action_position,kind,json FROM cleanup_review_action_members WHERE review=$id ORDER BY item_position,action_position,kind,position", ("$id", id)))
        {
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var key = (reader.GetInt32(0), reader.GetInt32(1), reader.GetString(2));
                if (!members.TryGetValue(key, out var list))
                {
                    list = [];
                    members.Add(key, list);
                }
                list.Add(reader.GetString(3));
            }
        }
        var labels = new Dictionary<int, List<string>>();
        await using (var command = ReportingDb.Command(connection, transaction,
            "SELECT item_position,label FROM cleanup_review_episode_labels WHERE review=$id ORDER BY item_position,position", ("$id", id)))
        {
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var key = reader.GetInt32(0);
                if (!labels.TryGetValue(key, out var list))
                {
                    list = [];
                    labels.Add(key, list);
                }
                list.Add(reader.GetString(1));
            }
        }
        T[] MemberValues<T>(int item, int action, string kind) => members.GetValueOrDefault((item, action, kind), [])
            .Select(value => JsonSerializer.Deserialize<T>(value, ModelJson.Options)!).ToArray();
        var complete = new List<CleanupReviewItem>();
        foreach (var item in items)
        {
            var completedActions = actions.GetValueOrDefault(item.Position, []).Select(action => action with
            {
                Files = files.GetValueOrDefault((item.Position, action.Position), []).ToArray(),
                AffectedSourceItemIds = MemberValues<string>(item.Position, action.Position, "affected"),
                EpisodeMonitoring = action.EpisodeMonitoring is null ? null : action.EpisodeMonitoring with
                {
                    SourceItemIds = MemberValues<string>(item.Position, action.Position, "monitoringSource"),
                    EpisodeIds = MemberValues<int>(item.Position, action.Position, "monitoringEpisode")
                }
            }).ToArray();
            complete.Add(item with { Actions = completedActions, EpisodeLabels = labels.GetValueOrDefault(item.Position, []).ToArray() });
        }
        if (complete.Count != count || Stamp(complete) != stamp)
        {
            throw new ReportingException("The captured action manifest is incomplete or changed. Prepare a fresh review.", 409);
        }
        return new()
        {
            Id = id,
            BatchId = batchId,
            BatchRevision = revision,
            CreatedAt = checkedAt,
            ExpiresAt = expiresAt,
            ConsumedAt = consumedAt,
            Stamp = stamp,
            Items = [.. complete]
        };
    }

    internal static string Stamp(IEnumerable<CleanupReviewItem> items) => CleanupActions.ReviewStamp(items);

    private static DateTimeOffset CurrentTime(TimeProvider clock, DateTimeOffset provided)
    {
        var current = clock.GetUtcNow();
        return current > provided ? current : provided;
    }

    private static async Task<bool> OwnedAsync(SqliteConnection connection, SqliteTransaction transaction,
        CleanupReviewJob job, long evidence, DateTimeOffset now, CancellationToken ct)
    {
        await using var command = ReportingDb.Command(connection, transaction, """
            SELECT EXISTS(SELECT 1 FROM cleanup_review_jobs j JOIN documents d ON d.type='CleanupBatch' AND d.id=j.batch
              WHERE j.batch=$batch AND j.revision=$revision AND j.generation=$generation AND j.status='running'
                AND j.owner=$owner AND j.lease_until>$now AND j.ready_requested=$ready AND j.deadline_stamp=json_extract(d.json,'$.deleteAfter')
                AND json_extract(d.json,'$.revision')=j.revision AND json_extract(d.json,'$.status') IN ('waiting','ready')
                AND json_extract(d.json,'$.cancellationRequestedAt') IS NULL
                AND NOT EXISTS(SELECT 1 FROM documents c WHERE c.type='CleanupCancellation' AND c.id=j.batch
                  AND json_extract(c.json,'$.revision')=j.revision)
                AND (SELECT generation FROM cleanup_review_evidence WHERE id=1)=$evidence)
            """, ("$batch", job.BatchId), ("$revision", job.Revision), ("$generation", job.Generation), ("$owner", job.Owner),
            ("$now", ReportingDb.Date(now)), ("$evidence", evidence), ("$ready", job.ForReady ? 1 : 0));
        return Convert.ToInt32(await command.ExecuteScalarAsync(ct).ConfigureAwait(false)) == 1;
    }
}
