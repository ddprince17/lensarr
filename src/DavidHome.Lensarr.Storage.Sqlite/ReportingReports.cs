using System.Text.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

internal static class ReportingReports
{
    internal static async Task<CursorPage<RecipientReport>> ReadAsync(string connectionString, string batchId, ListingRequest request, string? personId, CancellationToken ct)
    {
        var page = await ReadPageAsync(connectionString, batchId, request, personId, ct).ConfigureAwait(false);
        return new(page.Reports, page.HasMore, page.NextCursor, request.PageSize);
    }

    internal static async Task<CursorPage<AdminReportPreview>> AdminReadAsync(string connectionString, string batchId, ListingRequest request, CancellationToken ct)
    {
        var page = await ReadPageAsync(connectionString, batchId, request, null, ct).ConfigureAwait(false);
        return new([.. page.Reports.Select(report => new AdminReportPreview(report, Artwork(report, page.Batch, page.Snapshot, page.Impacts)))], page.HasMore, page.NextCursor, request.PageSize);
    }

    private static async Task<(RecipientReport[] Reports, CleanupBatch Batch, LibrarySnapshot Snapshot, IReadOnlyDictionary<string, string[]> Impacts, bool HasMore, string? NextCursor)> ReadPageAsync(
        string connectionString, string batchId, ListingRequest request, string? personId, CancellationToken ct)
    {
        var cursor = new ListingCursor(request, $"reports:{batchId}:{personId}", [new("name"), new("id")]);
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await ReportingDb.ConfigureAsync(connection, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        var batch = (await ReportingDb.ReadAsync<CleanupBatch>(connection, transaction,
            "SELECT json FROM documents WHERE type='CleanupBatch' AND id=$id", ct, ("$id", batchId)).ConfigureAwait(false)).SingleOrDefault()
            ?? throw new ReportingException("Cleanup batch not found.", 404);
        await using var command = ReportingDb.Command(connection, transaction, "");
        command.CommandText = $"""
            SELECT *,{cursor.Columns} FROM reporting_people WHERE {cursor.Predicate(command)}
            AND coalesce(json_extract(json,'$.isSystemIdentity'),0)=0
            AND ($person IS NULL AND json_extract(json,'$.reportEnabled')=1 OR id=$person)
            AND ($search='' OR instr(search,$search)>0) ORDER BY {cursor.OrderBy} LIMIT $limit
            """;
        cursor.AddPeriod(command, request);
        command.Parameters.AddWithValue("$person", (object?)personId ?? DBNull.Value);
        command.Parameters.AddWithValue("$search", request.Search?.Trim().ToUpperInvariant() ?? "");
        var people = await SqliteReportingQueries.PageAsync(command, request, cursor,
            reader => JsonSerializer.Deserialize<Person>((string)reader["json"], ModelJson.Options)!, ct).ConfigureAwait(false);
        var built = await BuildAsync(connection, transaction, batch, people.Items, ct).ConfigureAwait(false);
        return (built.Reports, batch, built.Snapshot, built.Impacts, people.HasMore, people.NextCursor);
    }

    internal static async Task<RecipientReport[]> CapturedAsync(string connectionString, string batchId, CancellationToken ct, string[]? personIds = null)
    {
        if (personIds is { Length: < 1 or > 100 })
        {
            throw new ReportingException("Review at most one hundred exact captured recipients at a time.");
        }
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await ReportingDb.ConfigureAsync(connection, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        var batch = (await ReportingDb.ReadAsync<CleanupBatch>(connection, transaction,
            "SELECT json FROM documents WHERE type='CleanupBatch' AND id=$id", ct, ("$id", batchId)).ConfigureAwait(false)).SingleOrDefault()
            ?? throw new ReportingException("Cleanup batch not found.", 404);
        var people = await ReportingDb.ReadAsync<Person>(connection, transaction,
            "SELECT json FROM reporting_people WHERE id IN (SELECT value FROM json_each($ids)) AND ($scope IS NULL OR id IN (SELECT value FROM json_each($scope)))", ct,
            ("$ids", JsonSerializer.Serialize(batch.NoticeRecipientIds)), ("$scope", personIds is null ? null : JsonSerializer.Serialize(personIds))).ConfigureAwait(false);
        return (await BuildAsync(connection, transaction, batch, people, ct).ConfigureAwait(false)).Reports;
    }

    internal static async Task<(RecipientReport[] Reports, LibrarySnapshot Snapshot, IReadOnlyDictionary<string, string[]> Impacts)> BuildAsync(SqliteConnection connection, SqliteTransaction transaction,
        CleanupBatch batch, Person[] people, CancellationToken ct, LibrarySnapshot? suppliedInventory = null, DateTimeOffset? asOf = null)
    {
        var inventory = suppliedInventory ?? await InventoryAsync(connection, transaction, batch, ct).ConfigureAwait(false);
        var snapshot = await RequestSnapshotAsync(connection, transaction, inventory, people, ct).ConfigureAwait(false);
        var unverified = ReportService.UnverifiedIdentities(batch, snapshot);
        var impacts = ReportService.SharedImpacts(batch, snapshot);
        return ([.. people.Select(person => ReportService.Build(batch, person, snapshot, unverified, sharedImpacts: impacts, now: asOf))], snapshot, impacts);
    }
    private static async Task<LibrarySnapshot> RequestSnapshotAsync(SqliteConnection connection, SqliteTransaction transaction,
        LibrarySnapshot inventory, Person[] people, CancellationToken ct)
    {
        var resolvedTitleKeys = JsonSerializer.Serialize(inventory.Titles.Select(title => title.Key));
        var personKeys = JsonSerializer.Serialize(people.Select(person => person.Id));
        var accounts = await ReportingDb.ReadAsync<ExternalUser>(connection, transaction, """
            SELECT DISTINCT json_set(u.json,'$.personId',a.person) FROM reporting_accounts a JOIN documents u ON u.type='ExternalUser' AND u.id=a.account
            WHERE a.person IN (SELECT value FROM json_each($keys))
            """, ct, ("$keys", personKeys)).ConfigureAwait(false);
        var requests = await ReportingDb.ReadAsync<MediaRequest>(connection, transaction, """
            SELECT r.json FROM documents r JOIN reporting_accounts a ON a.connection=json_extract(r.json,'$.connectionId') AND a.external=json_extract(r.json,'$.externalUserId')
            WHERE r.type='MediaRequest' AND a.person IN (SELECT value FROM json_each($people))
            AND EXISTS(SELECT 1 FROM reporting_titles t,json_each(t.json,'$.sources') s WHERE t.id IN (SELECT value FROM json_each($titles))
              AND t.kind=json_extract(r.json,'$.kind') AND (
                json_extract(r.json,'$.tmdbId')=json_extract(s.value,'$.providerIds.tmdb') OR json_extract(r.json,'$.tvdbId')=json_extract(s.value,'$.providerIds.tvdb')))
            GROUP BY a.connection,json_extract(r.json,'$.externalUserId'),json_extract(r.json,'$.kind'),json_extract(r.json,'$.tmdbId'),json_extract(r.json,'$.tvdbId'),
              json_extract(r.json,'$.is4K'),json_extract(r.json,'$.seasons')
            """, ct, ("$people", personKeys), ("$titles", resolvedTitleKeys)).ConfigureAwait(false);
        return inventory with { Users = accounts, People = people, Requests = requests };
    }

    internal static async Task<NoticeQueueCapture> CaptureQueueAsync(string connectionString, string batchId, CancellationToken ct)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await ReportingDb.ConfigureAsync(connection, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        var batch = (await ReportingDb.ReadAsync<CleanupBatch>(connection, transaction,
            "SELECT json FROM documents WHERE type='CleanupBatch' AND id=$id", ct, ("$id", batchId)).ConfigureAwait(false)).SingleOrDefault()
            ?? throw new ReportingException("Cleanup batch not found.", 404);
        var settings = (await ReportingDb.ReadAsync<AppSettings>(connection, transaction,
            "SELECT json FROM documents WHERE type='AppSettings' AND id='settings'", ct).ConfigureAwait(false)).SingleOrDefault() ?? new();
        var deliveries = await ReportingDb.ReadAsync<ReportDelivery>(connection, transaction,
            "SELECT json FROM documents WHERE type='ReportDelivery' AND json_extract(json,'$.batchId')=$batch AND json_extract(json,'$.batchRevision')=$revision",
            ct, ("$batch", batch.Id), ("$revision", batch.Revision)).ConfigureAwait(false);
        var recipients = await ReportingNoticeRecipients.ReadAsync(connection, transaction, batch.NoticeRecipientIds, ct).ConfigureAwait(false);
        var inventory = await InventoryAsync(connection, transaction, batch, ct, true).ConfigureAwait(false);
        var snapshot = await RequestSnapshotAsync(connection, transaction, inventory, recipients.People, ct).ConfigureAwait(false);
        var acknowledgementIds = JsonSerializer.Serialize(batch.NoticeRecipientIds.Select(id => NoticeRecipientAcknowledgementBinding.Id(batch, id)));
        var approvals = await ReportingDb.ReadAsync<NoticeRecipientAcknowledgement>(connection, transaction,
            "SELECT json FROM documents WHERE type='NoticeRecipientAcknowledgement' AND id IN (SELECT value FROM json_each($ids))", ct,
            ("$ids", acknowledgementIds)).ConfigureAwait(false);
        var revocations = await ReportingDb.ReadAsync<NoticeRecipientAcknowledgementRevocation>(connection, transaction,
            "SELECT json FROM documents WHERE type='NoticeRecipientAcknowledgementRevocation' AND id IN (SELECT value FROM json_each($ids))", ct,
            ("$ids", acknowledgementIds)).ConfigureAwait(false);
        return new NoticeQueueCapture(batch, settings, deliveries, snapshot.Connections, snapshot.Sources, snapshot.Titles, recipients.Accounts, recipients.People, snapshot.Requests)
        {
            Acknowledgements = approvals,
            RevokedAcknowledgementIds = revocations.Select(revocation => revocation.Id).ToArray()
        };
    }

    internal static IReadOnlyDictionary<string, CachedImage[]> Artwork(RecipientReport report, CleanupBatch batch, LibrarySnapshot snapshot, IReadOnlyDictionary<string, string[]> impacts)
    {
        var result = new Dictionary<string, CachedImage[]>(StringComparer.Ordinal);
        var enabled = snapshot.Connections.Where(connection => connection.Enabled).Select(connection => connection.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var entry in report.Requested.Concat(report.Other))
        {
            var target = batch.Targets.Single(target => target.ItemKey == entry.ItemKey);
            var key = target.ParentTitleKey ?? CleanupScopes.ParentKey(target.ItemKey);
            var title = snapshot.Titles.SingleOrDefault(candidate => candidate.Key == key || candidate.Aliases.Contains(key));
            if (title is null)
            {
                continue;
            }
            var selected = snapshot.Sources.Where(source => target.SourceItemIds.Contains(source.Id) && source.Available && enabled.Contains(source.ConnectionId)).ToArray();
            var images = title.Sources.Where(source => source.Available && enabled.Contains(source.ConnectionId) &&
                entry.AuthorizedLibraryIds.Contains(source.ConnectionId + ":" + source.LibraryId) &&
                (target.SourceItemIds.Length == 0 || (impacts.GetValueOrDefault(target.ItemKey) ?? []).Contains(source.ConnectionId + ":" + source.LibraryId) ||
                    selected.Any(item => item.Id == source.Id || item.Kind == MediaKind.Episode &&
                    item.ConnectionId == source.ConnectionId && item.SeriesExternalId == source.ExternalId && item.LibraryId == source.LibraryId)))
                .Select(source => source.PosterImage).OfType<CachedImage>().DistinctBy(image => image.Key).ToArray();
            if (images.Length > 0)
            {
                result[entry.ItemKey] = images;
            }
        }
        return result;
    }

    internal static async Task<bool> IdentitiesVerifiedAsync(string connectionString, string batchId, CancellationToken ct, bool recipientReview = false)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await ReportingDb.ConfigureAsync(connection, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        var batch = (await ReportingDb.ReadAsync<CleanupBatch>(connection, transaction,
            "SELECT json FROM documents WHERE type='CleanupBatch' AND id=$id", ct, ("$id", batchId)).ConfigureAwait(false)).SingleOrDefault()
            ?? throw new ReportingException("Cleanup batch not found.", 404);
        var snapshot = await InventoryAsync(connection, transaction, batch, ct, recipientReview).ConfigureAwait(false);
        return recipientReview ? NoticeRecipientReviewProof.Matches(batch, snapshot) : ReportService.UnverifiedIdentities(batch, snapshot).Count == 0;
    }

    internal static async Task<LibrarySnapshot> InventoryAsync(SqliteConnection connection, SqliteTransaction transaction, CleanupBatch batch, CancellationToken ct, bool includeReviewEpisodes = false)
    {
        var titleKeys = JsonSerializer.Serialize(batch.Targets.Select(target => target.ParentTitleKey ?? CleanupScopes.ParentKey(target.ItemKey)));
        var sourceKeys = JsonSerializer.Serialize(batch.Targets.SelectMany(target => target.SourceItemIds).Distinct());
        var titles = await ReportingDb.ReadAsync<CatalogTitle>(connection, transaction,
            """
            SELECT json FROM reporting_titles WHERE id IN (SELECT value FROM json_each($keys))
              OR id IN (SELECT title FROM reporting_items WHERE id IN (SELECT value FROM json_each($sources)))
            """, ct, ("$keys", titleKeys), ("$sources", sourceKeys)).ConfigureAwait(false);
        var movieKeys = JsonSerializer.Serialize(titles.Where(title => title.Kind == MediaKind.Movie).Select(title => title.Key));
        var sources = await ReportingDb.ReadAsync<SourceItem>(connection, transaction,
            """
            SELECT json FROM documents WHERE type='SourceItem' AND id IN (SELECT value FROM json_each($sources)
              UNION SELECT id FROM reporting_items WHERE title IN (SELECT value FROM json_each($titles)))
            """, ct, ("$sources", sourceKeys), ("$titles", movieKeys)).ConfigureAwait(false);
        if (includeReviewEpisodes)
        {
            var capturedIds = batch.Targets.SelectMany(target => target.SourceItemIds).ToHashSet(StringComparer.Ordinal);
            var selectedLeaves = sources.Where(source => source.Kind == MediaKind.Episode && capturedIds.Contains(source.Id)).ToArray();
            var rootIds = titles.Where(title => title.Kind == MediaKind.Series).SelectMany(title => title.Sources)
                .Where(root => capturedIds.Contains(root.Id) || selectedLeaves.Any(leaf => leaf.ConnectionId == root.ConnectionId &&
                    leaf.SeriesExternalId == root.ExternalId && leaf.LibraryId == root.LibraryId)).Select(source => source.Id).Distinct().ToArray();
            var currentRoots = await ReportingDb.ReadAsync<SourceItem>(connection, transaction,
                "SELECT json FROM documents WHERE type='SourceItem' AND id IN (SELECT value FROM json_each($ids))", ct,
                ("$ids", JsonSerializer.Serialize(rootIds))).ConfigureAwait(false);
            sources = sources.Concat(currentRoots).DistinctBy(source => source.Id).ToArray();
            var parents = sources.Where(source => source.Kind == MediaKind.Series).Select(source => new { source.ConnectionId, source.ExternalId }).ToArray();
            var episodes = await ReportingDb.ReadAsync<SourceItem>(connection, transaction,
                """
                SELECT json FROM documents WHERE type='SourceItem' AND
                  (json_extract(json,'$.connectionId'),json_extract(json,'$.seriesExternalId')) IN
                  (SELECT json_extract(value,'$.ConnectionId'),json_extract(value,'$.ExternalId') FROM json_each($parents))
                """, ct, ("$parents", JsonSerializer.Serialize(parents))).ConfigureAwait(false);
            sources = sources.Concat(episodes).DistinctBy(source => source.Id).ToArray();
        }
        var connections = await ReportingDb.ReadAsync<Connection>(connection, transaction, "SELECT json FROM documents WHERE type='Connection'", ct).ConfigureAwait(false);
        return new LibrarySnapshot(connections, sources, titles, [], [], [], [], [], [], []);
    }

}
