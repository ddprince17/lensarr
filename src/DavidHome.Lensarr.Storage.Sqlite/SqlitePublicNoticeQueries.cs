using System.Globalization;
using System.Text.Json;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>Reads bounded frozen notices using capability indexes, with no identity database or catalog/history scan.</summary>
public sealed class SqlitePublicNoticeQueries : IPublicNoticeQueries
{
    private readonly string _connectionString;

    /// <summary>Creates reporting-only public notice queries.</summary>
    /// <param name="path">The reporting database path.</param>
    public SqlitePublicNoticeQueries(string path)
    {
        _connectionString = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, DefaultTimeout = 5 }.ToString();
    }

    /// <inheritdoc />
    public async Task<PublicNoticeAccess?> AccessAsync(string grantId, CancellationToken ct)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        return await AccessAsync(connection, transaction, grantId, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<PublicNoticeKeepItem?> KeepItemAsync(string grantId, int position, CancellationToken ct)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await ReportingDb.ConfigureAsync(connection, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        var access = await AccessAsync(connection, transaction, grantId, ct).ConfigureAwait(false);
        if (access is null)
        {
            return null;
        }
        var plan = (await ReportingDb.ReadAsync<CleanupBatch>(connection, transaction,
            "SELECT json FROM documents WHERE type='CleanupBatch' AND id=$id", ct, ("$id", access.Grant.BatchId)).ConfigureAwait(false)).SingleOrDefault();
        return (await VerifyKeepItemsAsync(connection, transaction, access, plan, [position], DateTimeOffset.UtcNow, ct).ConfigureAwait(false))?.SingleOrDefault();
    }

    internal static async Task<PublicNoticeKeepItem[]?> VerifyKeepItemsAsync(SqliteConnection connection, SqliteTransaction transaction,
        PublicNoticeAccess access, CleanupBatch? plan, int[] positions, DateTimeOffset now, CancellationToken ct)
    {
        if (plan is null || positions.Length is < 1 or > 100 || positions.Any(position => position < 0 || position >= access.Grant.TotalItems) ||
            positions.Distinct().Count() != positions.Length)
        {
            return null;
        }
        var ids = positions.Select(position => access.Grant.Id + ":" + position.ToString("D10", CultureInfo.InvariantCulture)).ToArray();
        var frozen = await ReportingDb.ReadAsync<PublicNoticeItem>(connection, transaction,
            "SELECT json FROM documents WHERE type='PublicNoticeItem' AND id IN (SELECT value FROM json_each($ids))", ct,
            ("$ids", JsonSerializer.Serialize(ids))).ConfigureAwait(false);
        if (frozen.Length != positions.Length || frozen.Select(item => item.Position).Distinct().Count() != positions.Length ||
            frozen.Any(item => item.GrantId != access.Grant.Id || !positions.Contains(item.Position) ||
                item.Id != access.Grant.Id + ":" + item.Position.ToString("D10", CultureInfo.InvariantCulture)))
        {
            return null;
        }
        var originals = plan.Targets.Where(target => frozen.Any(item => item.Item.ItemKey == target.ItemKey)).ToArray();
        if (originals.Length != frozen.Length || originals.Select(target => target.ItemKey).Distinct().Count() != originals.Length)
        {
            return null;
        }
        var issuedMatches = access.Grant.KeepItemProofs.Length == access.Grant.TotalItems && frozen.All(item =>
            NoticeTokens.Equal(access.Grant.KeepItemProofs[item.Position], NoticeTokens.KeepItemHash(item)) &&
            NoticeRecipientReviewProof.MatchesIssued(originals.Single(target => target.ItemKey == item.Item.ItemKey), item.Target));
        if (!issuedMatches)
        {
            return frozen.Select(item => new PublicNoticeKeepItem(access, item, false)).ToArray();
        }
        var selected = plan with { Targets = [.. originals] };
        var inventory = await ReportingReports.InventoryAsync(connection, transaction, selected, ct, true).ConfigureAwait(false);
        var report = ReportService.Build(selected, access.Person, inventory, now: now);
        var current = report.Requested.Concat(report.Other).ToDictionary(item => item.ItemKey, StringComparer.Ordinal);
        var verified = NoticeRecipientReviewProof.Matches(selected, inventory) && !report.IdentityVerificationFailed;
        var byPosition = frozen.ToDictionary(item => item.Position);
        return positions.Select(position =>
        {
            var item = byPosition[position];
            return new PublicNoticeKeepItem(access, item, verified && current.TryGetValue(item.Item.ItemKey, out var entitled) &&
                item.Item.AuthorizedLibraryIds.Intersect(entitled.AuthorizedLibraryIds, StringComparer.Ordinal).Any());
        }).ToArray();
    }

    /// <inheritdoc />
    public async Task<PublicNoticeRead?> PageAsync(string grantId, string search, int after, int pageSize, CancellationToken ct, NoticeItemFilter filter = NoticeItemFilter.All, string? keepProofHash = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pageSize, 50);
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await ReportingDb.ConfigureAsync(connection, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        var access = await AccessAsync(connection, transaction, grantId, ct).ConfigureAwait(false);
        if (access is null)
        {
            return null;
        }
        var match = search.Length == 0 || search == "\0" ? "" : "grant_key : \"" + grantId + "\" AND search : (" +
            string.Join(" AND ", search.Split(' ').Select(word => "\"" + word + "\"*")) + ")";
        var matching = search == "\0" ? "SELECT rowid FROM public_notice_items WHERE 0" : search.Length == 0
            ? "SELECT rowid FROM public_notice_items WHERE grant_key=$grant"
            : "SELECT rowid FROM public_notice_search WHERE public_notice_search MATCH $match";
        var section = filter switch
        {
            NoticeItemFilter.All => "",
            NoticeItemFilter.Related => " AND json_extract(d.json,'$.requested')=1",
            NoticeItemFilter.Other => " AND json_extract(d.json,'$.requested')=0",
            _ => throw new ArgumentOutOfRangeException(nameof(filter))
        };
        // The grant/position index bounds this JSON predicate to one immutable notice (at most the legal plan size).
        var from = " FROM public_notice_items i JOIN documents d ON d.type='PublicNoticeItem' AND d.id=i.id WHERE i.grant_key=$grant" + section;
        var searchPredicate = search.Length == 0 ? "" : " AND i.rowid IN (" + matching + ")";
        var filterTotal = access.Grant.TotalItems;
        if (filter != NoticeItemFilter.All)
        {
            await using var count = ReportingDb.Command(connection, transaction, "SELECT count(*)" + from, ("$grant", grantId));
            filterTotal = Convert.ToInt32(await count.ExecuteScalarAsync(ct).ConfigureAwait(false));
        }
        var matches = filterTotal;
        if (search.Length > 0)
        {
            await using var count = ReportingDb.Command(connection, transaction, "SELECT count(*)" + from + searchPredicate,
                ("$grant", grantId), ("$match", match));
            matches = Convert.ToInt32(await count.ExecuteScalarAsync(ct).ConfigureAwait(false));
        }
        var rows = await ReportingDb.ReadAsync<PublicNoticeItem>(connection, transaction, "SELECT d.json" + from +
            " AND i.position>$after" + searchPredicate + " ORDER BY i.position,i.id LIMIT $limit", ct,
            ("$grant", grantId), ("$after", after), ("$limit", pageSize + 1), ("$match", match)).ConfigureAwait(false);
        var hasMore = rows.Length > pageSize;
        rows = [.. rows.Take(pageSize)];
        var keepStates = new Dictionary<int, string>();
        if (keepProofHash is not null && access.Grant.KeepProofHash.Length == 64 && NoticeTokens.Equal(access.Grant.KeepProofHash, keepProofHash))
        {
            var ids = rows.ToDictionary(row => Identity.For(access.Grant.BatchId, row.Item.ItemKey, access.Grant.PersonId), row => row.Position);
            var keeps = await ReportingDb.ReadAsync<KeepRequest>(connection, transaction,
                "SELECT json FROM documents WHERE type='KeepRequest' AND id IN (SELECT value FROM json_each($ids))", ct,
                ("$ids", JsonSerializer.Serialize(ids.Keys))).ConfigureAwait(false);
            foreach (var keep in keeps)
            {
                keepStates[ids[keep.Id]] = keep.Status is "pending" or "accepted" or "declined" ? keep.Status : "reviewRequired";
            }
        }
        var batch = new CleanupBatch { Targets = [.. rows.Select(row => row.Target)] };
        var inventory = await ReportingReports.InventoryAsync(connection, transaction, batch, ct).ConfigureAwait(false);
        var unverified = ReportService.UnverifiedIdentities(batch, inventory);
        var entitled = ReportService.Build(batch, access.Person, inventory, unverified);
        var currentItems = entitled.Requested.Concat(entitled.Other).ToDictionary(item => item.ItemKey, StringComparer.Ordinal);
        return new PublicNoticeRead(access, rows, matches, hasMore, unverified.Count == 0 && rows.All(row =>
            currentItems.TryGetValue(row.Item.ItemKey, out var current) && (row.Target.NoticeAssetFingerprint.Length == 0 ||
                row.Item.AuthorizedLibraryIds.Intersect(current.AuthorizedLibraryIds, StringComparer.Ordinal).Any())))
        {
            FilterTotal = filterTotal,
            KeepStates = keepStates
        };
    }

    internal static async Task<PublicNoticeAccess?> AccessAsync(SqliteConnection connection, SqliteTransaction transaction, string grantId, CancellationToken ct)
    {
        await using var command = ReportingDb.Command(connection, transaction, """
            SELECT g.json,p.json,json_extract(b.json,'$.status'),json_extract(b.json,'$.revision'),
                json_extract(b.json,'$.noticesStartedAt'),json_extract(b.json,'$.noticesCompletedAt'),
                json_extract(b.json,'$.deleteAfter'),json_extract(b.json,'$.noticeDays'),
                (EXISTS(SELECT 1 FROM json_each(b.json,'$.noticeRecipientIds') WHERE value=json_extract(g.json,'$.personId'))
                    AND NOT EXISTS(SELECT 1 FROM json_each(b.json,'$.noticeExclusions') WHERE json_extract(value,'$.personId')=json_extract(g.json,'$.personId'))),
                (json_extract(b.json,'$.cancellationRequestedAt') IS NOT NULL OR coalesce(json_extract(c.json,'$.revision')=json_extract(g.json,'$.revision'),0)),t.revoked,t.deadline,a.json,
                EXISTS(SELECT 1 FROM documents r WHERE r.type='NoticeRecipientAcknowledgementRevocation' AND r.id=a.id),
                CASE WHEN a.id IS NOT NULL OR json_extract(g.json,'$.currentNoticeScopeCapture') IS NOT NULL THEN b.json ELSE NULL END,
                EXISTS(SELECT 1 FROM documents r WHERE r.type='CurrentNoticeScopeCaptureRevocation'
                    AND json_extract(r.json,'$.batchId')=json_extract(g.json,'$.currentNoticeScopeCapture.batchId')
                    AND json_extract(r.json,'$.revision')=json_extract(g.json,'$.currentNoticeScopeCapture.revision')
                    AND json_extract(r.json,'$.personId')=json_extract(g.json,'$.currentNoticeScopeCapture.personId'))
            FROM public_notice_grants t JOIN documents g ON g.type='PublicNoticeGrant' AND g.id=t.id
            JOIN documents b ON b.type='CleanupBatch' AND b.id=json_extract(g.json,'$.batchId')
            JOIN documents p ON p.type='Person' AND p.id=json_extract(g.json,'$.personId')
            LEFT JOIN documents a ON a.type='NoticeRecipientAcknowledgement' AND a.id=json_extract(g.json,'$.recipientAcknowledgementId')
            LEFT JOIN documents c ON c.type='CleanupCancellation' AND c.id=b.id WHERE t.id=$grant
            """, ("$grant", grantId));
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }
        var status = Enum.TryParse<BatchStatus>(reader.GetString(2), true, out var parsed) ? parsed : (BatchStatus)(-1);
        return new PublicNoticeAccess(JsonSerializer.Deserialize<PublicNoticeGrant>(reader.GetString(0), ModelJson.Options)!,
            JsonSerializer.Deserialize<Person>(reader.GetString(1), ModelJson.Options)!, status, reader.GetInt32(3),
            Date(reader, 4), Date(reader, 5), Date(reader, 6), reader.GetInt32(7), reader.GetBoolean(8), reader.GetBoolean(9), reader.GetBoolean(10), Date(reader, 11),
            reader.IsDBNull(12) ? null : JsonSerializer.Deserialize<NoticeRecipientAcknowledgement>(reader.GetString(12), ModelJson.Options), reader.GetBoolean(13))
        {
            AcknowledgedPlan = reader.IsDBNull(14) ? null : JsonSerializer.Deserialize<CleanupBatch>(reader.GetString(14), ModelJson.Options),
            CurrentScopeCaptureRevoked = reader.GetBoolean(15)
        };
    }

    private static DateTimeOffset? Date(SqliteDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null :
        DateTimeOffset.Parse(reader.GetString(ordinal), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
