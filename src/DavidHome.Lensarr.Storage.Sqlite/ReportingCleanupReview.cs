using System.Text.Json;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>Exact frozen-key review evidence from indexed policy summaries and current physical inventory.</summary>
internal static class ReportingCleanupReview
{
    internal static async Task<CleanupCandidate[]> ReadAsync(SqliteConnection connection, SqliteTransaction transaction,
        CleanupBatch batch, DateTimeOffset now, CancellationToken ct, Action<DateTimeOffset>? timeBoundary = null, bool verifyFingerprint = true)
    {
        CleanupService.Validate(batch.Policy);
        var keys = JsonSerializer.Serialize(batch.Targets.Select(target => target.ItemKey).Distinct());
        ReportingTvPolicy.Configure(connection, batch.Policy, now, timeBoundary is null ? null : boundary =>
        {
            // Indexed dates have millisecond precision; expire conservatively before their rounded predicate boundary.
            timeBoundary(boundary == DateTimeOffset.MaxValue ? boundary : boundary.AddMilliseconds(-1));
        });
        using var prepareActivity = ReportingActivity.Source.StartActivity("cleanup.proof.prepare");
        await using var prepared = new PreparedCleanupReadiness(connection, transaction);
        await prepared.PrepareAsync("WITH visible AS (SELECT id,root,parent,kind,level,season,episode FROM reporting_tv_discovery " +
            "WHERE id IN (SELECT value FROM json_each($selected)))", command =>
            {
                command.Parameters.AddWithValue("$selected", keys);
                command.Parameters.AddWithValue("$libraries", JsonSerializer.Serialize(batch.Policy.LibraryIds));
            }, ct, currentPlan: batch).ConfigureAwait(false);
        prepareActivity?.Dispose();
        using var metadataActivity = ReportingActivity.Source.StartActivity("cleanup.proof.metadata");
        var rows = new List<TvScopeRow>();
        await using (var command = ReportingDb.Command(connection, transaction,
            "SELECT * FROM reporting_tv_discovery WHERE id IN (SELECT value FROM json_each($keys))", ("$keys", keys)))
        {
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                rows.Add(ReportingTvScopeMetadata.Read(reader));
            }
        }
        var selection = rows.ToArray();
        var contexts = await ReportingTvScopeMetadata.ContextAsync(connection, transaction, selection, ct).ConfigureAwait(false);
        metadataActivity?.Dispose();
        using var policyActivity = ReportingActivity.Source.StartActivity("cleanup.proof.policy");
        var eligibility = await ReportingTvPolicy.ReadPreparedAsync(connection, transaction, selection, contexts, ct).ConfigureAwait(false);
        policyActivity?.Dispose();
        using var metricsActivity = ReportingActivity.Source.StartActivity("cleanup.proof.metrics");
        var request = new ListingRequest();
        var cursor = new ListingCursor(request, "cleanup-final-review", [new("id")], now);
        var metrics = await ReportingTvScopeMetadata.MetricsAsync(connection, transaction, selection, request, batch.Policy, cursor, ct).ConfigureAwait(false);
        metricsActivity?.Dispose();
        using var inventoryActivity = ReportingActivity.Source.StartActivity("cleanup.proof.inventory");
        var flags = new Dictionary<string, long>(StringComparer.Ordinal);
        await using (var command = ReportingDb.Command(connection, transaction,
            "SELECT id,inventory_flags FROM temp.prepared_cleanup_rows WHERE id IN (SELECT value FROM json_each($keys))", ("$keys", keys)))
        {
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                flags.Add(reader.GetString(0), reader.GetInt64(1));
            }
        }
        var identities = await ReportingDb.ReadAsync<ContentIdentity>(connection, transaction,
            "SELECT json FROM documents WHERE type='ContentIdentity' AND id IN (SELECT value FROM json_each($ids))", ct,
            ("$ids", JsonSerializer.Serialize(selection.Select(row => row.Root).Distinct()))).ConfigureAwait(false);
        var roots = await ReportingDb.ReadAsync<SourceItem>(connection, transaction,
            "SELECT json FROM documents WHERE type='SourceItem' AND id IN (SELECT value FROM json_each($ids))", ct,
            ("$ids", JsonSerializer.Serialize(identities.SelectMany(identity => identity.SourceItemIds).Distinct()))).ConfigureAwait(false);
        var leaves = await ReportingDb.ReadAsync<SourceItem>(connection, transaction,
            "SELECT d.json FROM json_each($roots) selected CROSS JOIN reporting_tv_sources s CROSS JOIN documents d " +
            "WHERE s.root=selected.value AND d.type='SourceItem' AND d.id=s.id", ct,
            ("$roots", JsonSerializer.Serialize(selection.Select(row => row.Root).Distinct()))).ConfigureAwait(false);
        var connections = await ReportingDb.ReadAsync<Connection>(connection, transaction,
            "SELECT json FROM documents WHERE type='Connection'", ct).ConfigureAwait(false);
        inventoryActivity?.Dispose();
        using var resolveActivity = ReportingActivity.Source.StartActivity("cleanup.proof.resolve");
        var catalog = CatalogService.BuildCatalog(connections, roots.Concat(leaves).DistinctBy(source => source.Id).ToArray(), identities);
        var result = new List<CleanupCandidate>();
        foreach (var row in selection)
        {
            var facts = eligibility[row.Key];
            var reasons = ReportingCleanupReadiness.Reasons(flags[row.Key]).ToList();
            reasons.AddRange(facts.BlockingReasons);
            reasons.AddRange(facts.OwnReasons.Concat(facts.AncestorReasons.Where(reason => CleanupPolicyRules.Eligible(reason.Code) == false)).Select(reason => reason.Message));
            var scope = CleanupScopes.Resolve(catalog, row.Key, batch.Policy.LibraryIds);
            reasons.AddRange(scope.ScopeReasons);
            var target = batch.Targets.Single(target => target.ItemKey == row.Key);
            if (verifyFingerprint && scope.Fingerprint != target.Fingerprint)
            {
                reasons.Add("The title or its files changed after this plan was created. Create a new draft.");
            }
            result.Add(new(metrics[row.Key] with { Item = scope }, reasons.Count == 0, [.. reasons.Distinct()]) { Eligibility = facts });
        }
        resolveActivity?.Dispose();
        return [.. result];
    }
}
