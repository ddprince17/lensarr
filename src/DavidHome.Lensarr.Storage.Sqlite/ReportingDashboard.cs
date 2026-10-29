using System.Globalization;
using System.Text.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

internal static class ReportingDashboard
{
    internal static async Task<DashboardMetrics> ReadAsync(string connectionString, int? days, string? personId, bool administrator, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var request = new ListingRequest { Days = days, PageSize = 6 };
        var cursor = new ListingCursor(request, "dashboard", [new("recorded", true), new("coalesce(provider,-1)", true), new("id")], now);
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await ReportingDb.ConfigureAsync(connection, ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        var connections = await ReportingDb.ReadAsync<Connection>(connection, transaction,
            "SELECT json FROM documents WHERE type='Connection' ORDER BY id", ct).ConfigureAwait(false);
        var settings = (await ReportingDb.ReadAsync<AppSettings>(connection, transaction,
            "SELECT json FROM documents WHERE type='AppSettings' AND id='settings'", ct).ConfigureAwait(false)).SingleOrDefault() ?? new();
        var totals = await TotalsAsync(connection, transaction, request, cursor, ct).ConfigureAwait(false);
        var duration = new Dictionary<string, WatchTimeMetrics>();
        var watchTime = new WatchTimeMetrics();
        await using (var command = ReportingDb.Command(connection, transaction, "WITH " + ReportingSql.Period + ReportingDashboardSql.Durations))
        {
            cursor.AddPeriod(command, request);
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var time = ReportingMetrics.Watch(reader, true);
                if (reader["server"] is string server)
                {
                    duration[server] = time;
                }
                else
                {
                    watchTime = time;
                }
            }
        }

        var sources = await SourcesAsync(connection, transaction, connections, duration, request, cursor, ct).ConfigureAwait(false);
        var topTitles = (await SqliteReportingQueries.TitlesPageAsync(connection, transaction, request, cursor, ct).ConfigureAwait(false)).Items;
        if (administrator)
        {
            await AddViewersAsync(connection, transaction, topTitles, request, cursor, ct).ConfigureAwait(false);
            for (var index = 0; index < topTitles.Length; index++)
            {
                var item = topTitles[index].Item;
                var leaves = new List<SourceItem>();
                foreach (var server in item.Sources.Select(source => source.ConnectionId).Distinct())
                {
                    leaves.AddRange(await ReportingFiles.PreviewAsync(connection, transaction, item.Key, server, ct).ConfigureAwait(false));
                }
                topTitles[index] = topTitles[index] with { Item = item with { Leaves = [.. leaves] } };
            }
        }
        var topPeople = administrator ? (await SqliteReportingQueries.PeoplePageAsync(connection, transaction,
            request with { PageSize = 5 }, null, ct, now).ConfigureAwait(false)).Items : [];
        var personal = personId is null ? null : (await SqliteReportingQueries.PeoplePageAsync(connection, transaction,
            request with { PageSize = 1 }, personId, ct, now).ConfigureAwait(false)).Items.SingleOrDefault();
        return totals with
        {
            Connections = connections,
            WatchTime = watchTime,
            Sources = sources,
            TopTitles = topTitles,
            TopPeople = topPeople,
            Personal = personal,
            Timeline = await TimelineAsync(connection, transaction, now, days, ct).ConfigureAwait(false),
            EstimatedBytes = await BytesAsync(connection, transaction, connections, ct).ConfigureAwait(false),
            CleanupSummary = administrator ? await ReportingCleanup.SummarizeAsync(connection, transaction, connections, settings, now, ct).ConfigureAwait(false) : null,
            UnmatchedAccounts = administrator ? await UnmatchedAsync(connection, transaction, ct).ConfigureAwait(false) : 0,
            MinimumPlaySeconds = settings.MinimumPlaySeconds,
            Warnings = [.. connections.Where(c => c.Enabled && c.Error is not null).Select(c => c.Name + " needs attention")]
        };
    }

    private static async Task<DashboardMetrics> TotalsAsync(SqliteConnection connection, SqliteTransaction transaction,
        ListingRequest request, ListingCursor cursor, CancellationToken ct)
    {
        await using var command = ReportingDb.Command(connection, transaction, "WITH " + ReportingSql.Period + """
            SELECT (SELECT count(*) FROM reporting_titles WHERE kind='movie') movies,
              (SELECT count(*) FROM reporting_titles WHERE kind='series') series,
              sum(p.title_plays) plays,sum(p.native) native,sum(p.records) sessions,
              count(DISTINCT CASE WHEN p.person<>'' AND (p.title_plays>0 OR p.native>0) THEN p.person END) viewers,
              (SELECT count(*) FROM reporting_titles t JOIN reporting_events e ON e.title=t.id
                WHERE json_extract(e.json,'$.activeSeconds') IS NOT NULL AND ($all OR e.started>=$since)) measured
            FROM period p JOIN reporting_titles t ON t.id=p.title
            """);
        cursor.AddPeriod(command, request);
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await reader.ReadAsync(ct).ConfigureAwait(false);
        return new()
        {
            Movies = ReportingMetrics.Number(reader, "movies"),
            Series = ReportingMetrics.Number(reader, "series"),
            Plays = ReportingMetrics.Number(reader, "plays"),
            NativeHistoryPlays = ReportingMetrics.Number(reader, "native"),
            Sessions = ReportingMetrics.Number(reader, "sessions"),
            MeasuredSessions = ReportingMetrics.Number(reader, "measured"),
            UniqueViewers = ReportingMetrics.Number(reader, "viewers")
        };
    }

    private static async Task<PersonActivitySource[]> SourcesAsync(SqliteConnection connection, SqliteTransaction transaction,
        Connection[] connections, Dictionary<string, WatchTimeMetrics> duration, ListingRequest request, ListingCursor cursor, CancellationToken ct)
    {
        var recorded = new Dictionary<string, int>();
        await using (var command = ReportingDb.Command(connection, transaction, "WITH " + ReportingSql.Period + """
            SELECT p.server,sum(p.plays)+sum(p.native) recorded FROM period p JOIN reporting_titles t ON t.id=p.title GROUP BY p.server
            """))
        {
            cursor.AddPeriod(command, request);
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                recorded[reader.GetString(0)] = reader.GetInt32(1);
            }
        }
        var sources = new List<PersonActivitySource>();
        foreach (var server in connections.Where(c => c.Enabled && c.Kind is ProviderKind.Plex or ProviderKind.Jellyfin).OrderBy(c => c.Name).ThenBy(c => c.Id))
        {
            var providers = new HashSet<ProviderKind>();
            foreach (var provider in connections.Where(c => c.Enabled))
            {
                await using var command = ReportingDb.Command(connection, transaction, """
                    SELECT EXISTS(SELECT 1 FROM reporting_events WHERE connection=$connection AND server=$media
                      AND ($all OR started>=$since))
                    """, ("$connection", provider.Id), ("$media", server.Id));
                cursor.AddPeriod(command, request);
                if (Convert.ToInt32(await command.ExecuteScalarAsync(ct).ConfigureAwait(false)) != 0)
                {
                    providers.Add(provider.Kind);
                }
            }
            sources.Add(new()
            {
                ConnectionId = server.Id,
                Name = server.Name,
                Provider = server.Kind,
                EvidenceProviders = [.. providers.Order()],
                RecordedPlays = recorded.GetValueOrDefault(server.Id),
                WatchTime = duration.GetValueOrDefault(server.Id) ?? new(),
                LastSuccessfulSync = server.LastSuccessfulSync,
                NeedsAttention = server.Error is not null
            });
        }
        return [.. sources];
    }

    private static async Task<DashboardTimelinePoint[]> TimelineAsync(SqliteConnection connection, SqliteTransaction transaction,
        DateTimeOffset now, int? days, CancellationToken ct)
    {
        var count = Math.Min(days ?? 30, 90);
        var first = now.UtcDateTime.Date.AddDays(1 - count);
        var firstDay = first.Ticks / TimeSpan.TicksPerDay;
        await using var command = ReportingDb.Command(connection, transaction, """
            SELECT p.day,sum(p.plays) plays,sum(p.native) native,sum(p.known) known,
              coalesce(sum(p.runtime),0)+coalesce(sum(p.activity),0) estimated,sum(p.runtime_n)+sum(p.activity_n) estimates
            FROM reporting_daily p JOIN reporting_titles t ON t.id=p.title
            WHERE p.day>=$first AND p.day<$last GROUP BY p.day
            """, ("$first", firstDay), ("$last", firstDay + count));
        var points = new Dictionary<long, DashboardTimelinePoint>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            points[reader.GetInt64(0)] = new()
            {
                Plays = ReportingMetrics.Number(reader, "plays"),
                Native = ReportingMetrics.Number(reader, "native"),
                Hours = ReportingMetrics.Hours(reader, "known") ?? 0,
                EstimatedHours = ReportingMetrics.Hours(reader, "estimated") ?? 0,
                EstimatedPlays = ReportingMetrics.Number(reader, "estimates")
            };
        }
        return [.. Enumerable.Range(0, count).Select(index => (points.GetValueOrDefault(firstDay + index) ?? new()) with
        {
            Date = first.AddDays(index).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
        })];
    }

    private static async Task<long> BytesAsync(SqliteConnection connection, SqliteTransaction transaction, Connection[] connections, CancellationToken ct)
    {
        var map = connections.ToDictionary(c => c.Id);
        connection.CreateFunction<string, string, string>("dashboard_asset", (server, path) => AssetIdentity.Key(map[server], new(path, null), out _));
        await using var command = ReportingDb.Command(connection, transaction, """
            SELECT coalesce(sum(size),0) FROM (
              SELECT dashboard_asset(i.connection,json_extract(file.value,'$.path')) asset,
                max(coalesce(json_extract(file.value,'$.sizeBytes'),0)) size
              FROM reporting_items i JOIN documents s ON s.type='SourceItem' AND s.id=i.id
              JOIN reporting_titles t ON t.id=i.title,json_each(s.json,'$.files') file
              WHERE json_extract(t.json,'$.sharedAssetsVerified')=1 AND json_extract(s.json,'$.available')=1
                AND EXISTS(SELECT 1 FROM json_each(t.json,'$.sources') root WHERE json_extract(root.value,'$.connectionId')=i.connection AND
                  (json_extract(s.json,'$.kind')='movie' AND json_extract(root.value,'$.id')=s.id OR
                    json_extract(s.json,'$.kind')='episode' AND json_extract(root.value,'$.externalId')=json_extract(s.json,'$.seriesExternalId')))
              GROUP BY asset)
            """);
        return Convert.ToInt64(await command.ExecuteScalarAsync(ct).ConfigureAwait(false));
    }

    private static async Task AddViewersAsync(SqliteConnection connection, SqliteTransaction transaction, TitleMetrics[] titles,
        ListingRequest request, ListingCursor cursor, CancellationToken ct)
    {
        await using var command = ReportingDb.Command(connection, transaction, "WITH " + ReportingSql.Period + """
            SELECT title,json_group_array(person) FROM (
              SELECT DISTINCT title,person FROM period WHERE person<>'' AND (title_plays>0 OR native>0)
                AND title IN (SELECT value FROM json_each($titles)) ORDER BY title,person) GROUP BY title
            """, ("$titles", JsonSerializer.Serialize(titles.Select(t => t.Item.Key))));
        cursor.AddPeriod(command, request);
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var index = Array.FindIndex(titles, title => title.Item.Key == reader.GetString(0));
            titles[index] = titles[index] with { ViewerIds = JsonSerializer.Deserialize<string[]>(reader.GetString(1))! };
        }
    }

    private static async Task<int> UnmatchedAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken ct)
    {
        await using var command = ReportingDb.Command(connection, transaction, """
            SELECT count(*) FROM documents u JOIN documents c ON c.type='Connection' AND c.id=json_extract(u.json,'$.connectionId')
            WHERE u.type='ExternalUser' AND json_extract(c.json,'$.kind') IN ('seerr','tautulli')
              AND (SELECT count(*) FROM documents peer WHERE peer.type='ExternalUser'
                AND json_extract(peer.json,'$.personId')=json_extract(u.json,'$.personId'))=1
            """);
        return Convert.ToInt32(await command.ExecuteScalarAsync(ct).ConfigureAwait(false));
    }
}
