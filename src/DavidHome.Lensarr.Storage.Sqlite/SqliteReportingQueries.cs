using System.Text.Json;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

/// <summary>Indexed, bounded reporting reads. No listing loads a complete document snapshot.</summary>
public sealed class SqliteReportingQueries : IReportingQueries, IPlaybackScopeQueries
{
    private readonly string connectionString;

    /// <summary>Creates a query service for the application's SQLite database.</summary>
    /// <param name="path">The initialized application database path.</param>
    public SqliteReportingQueries(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly,
            DefaultTimeout = 30
        }.ToString();
    }

    /// <inheritdoc />
    public Task<NoticeRecipientPage> NoticeRecipientStatusesAsync(string batchId, ListingRequest request, DateTimeOffset now, CancellationToken cancellationToken = default) =>
        ReportingNoticeRecipientDirectory.ReadAsync(connectionString, batchId, request, now, cancellationToken);

    /// <inheritdoc />
    public Task<NoticePreparationSummary> NoticePreparationAsync(string batchId, DateTimeOffset now, CancellationToken cancellationToken = default) =>
        ReportingNoticeRecipientDirectory.SummaryAsync(connectionString, batchId, now, cancellationToken);

    /// <inheritdoc />
    public Task<NoticeRecipientFacts> NoticeRecipientFactsAsync(string personId, CancellationToken cancellationToken = default) =>
        ReportingNoticeRecipients.ReadForPersonAsync(connectionString, personId, cancellationToken);

    /// <inheritdoc />
    public Task<NoticeQueueCapture> CaptureNoticeQueueAsync(string batchId, CancellationToken cancellationToken = default) =>
        ReportingReports.CaptureQueueAsync(connectionString, batchId, cancellationToken);

    /// <inheritdoc />
    public Task<bool> NoticeReviewSelectionVerifiedAsync(string batchId, CancellationToken cancellationToken = default) =>
        ReportingReports.IdentitiesVerifiedAsync(connectionString, batchId, cancellationToken, true);

    /// <inheritdoc />
    public Task<RecipientReport[]> CapturedNoticeReportsAsync(string batchId, CancellationToken cancellationToken = default, string[]? personIds = null) =>
        ReportingReports.CapturedAsync(connectionString, batchId, cancellationToken, personIds);

    /// <inheritdoc />
    public async Task<bool> HasNoticeHistoryAsync(string batchId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT EXISTS(SELECT 1 FROM documents WHERE type='ReportDelivery' AND json_extract(json,'$.batchId')=$batch) OR EXISTS(SELECT 1 FROM public_notice_grants WHERE batch=$batch) OR EXISTS(SELECT 1 FROM documents WHERE type='CleanupReadyNotification' AND json_extract(json,'$.batchId')=$batch)";
        command.Parameters.AddWithValue("$batch", batchId);
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)) != 0;
    }

    /// <inheritdoc />
    public async Task<ReportDelivery[]> NoticeDeliveriesAsync(string batchId, int revision, CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        return await ReportingDb.ReadAsync<ReportDelivery>(connection, transaction,
            "SELECT json FROM documents WHERE type='ReportDelivery' AND json_extract(json,'$.batchId')=$batch AND json_extract(json,'$.batchRevision')=$revision",
            cancellationToken, ("$batch", batchId), ("$revision", revision)).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<CursorPage<TitleMetrics>> TitlesAsync(ListingRequest request, CancellationToken cancellationToken = default)
    {
        var order = TitleOrder(request.Sort);
        var cursor = new ListingCursor(request, "titles", order);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        var page = await TitlesPageAsync(connection, transaction, request, cursor, cancellationToken).ConfigureAwait(false);
        return page;
    }

    /// <inheritdoc />
    public async Task<CursorPage<PersonMetrics>> PeopleAsync(ListingRequest request, string? authorizedPersonId = null, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: true);
        return await PeoplePageAsync(connection, transaction, request, authorizedPersonId, cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<CursorPage<PersonMetrics>> PeoplePageAsync(SqliteConnection connection, SqliteTransaction transaction,
        ListingRequest request, string? authorizedPersonId, CancellationToken cancellationToken, DateTimeOffset? asOf = null)
    {
        var order = request.Sort switch
        {
            null or "hours" => new[] { new ListingOrder("coalesce(hours,-1)", true), new ListingOrder("recorded", true), new ListingOrder("coalesce(provider,-1)", true), new ListingOrder("id") },
            "plays" => [new("recorded", true), new("coalesce(provider,-1)", true), new("id")],
            "name" => [new("name"), new("id")],
            "recent" => [new("last", true), new("id")],
            _ => throw new ReportingException("Choose a valid people sort.")
        };
        if (request.Activity is not ("all" or "active" or "inactive") || request.Platform is { } platform && !Enum.IsDefined(platform))
        {
            throw new ReportingException("Choose a valid activity and platform filter.");
        }

        var cursor = new ListingCursor(request, "people:" + authorizedPersonId, order, asOf);
        await using var command = ReportingDb.Command(connection, transaction, "");
        command.CommandText = "WITH " + (authorizedPersonId is null ? ReportingSql.Period : ReportingSql.ScopedPeriod(" AND person=$person")) + ReportingSql.People + $"""
            SELECT *,{cursor.Columns} FROM metrics WHERE {cursor.Predicate(command)}
            AND ($person IS NULL OR id=$person) AND ($search='' OR instr(search,$search)>0)
            AND ($platform IS NULL OR EXISTS(SELECT 1 FROM reporting_accounts a JOIN documents c ON c.type='Connection' AND c.id=a.connection
              WHERE a.person=metrics.id AND json_extract(c.json,'$.kind')=$platform))
            AND ($activity='all' OR (recorded>0 OR unique_titles>0 OR coalesce(hours,0)>0)=($activity='active'))
            ORDER BY {cursor.OrderBy} LIMIT $limit
            """;
        cursor.AddPeriod(command, request);
        command.Parameters.AddWithValue("$person", (object?)authorizedPersonId ?? DBNull.Value);
        command.Parameters.AddWithValue("$search", request.Search?.Trim().ToUpperInvariant() ?? "");
        command.Parameters.AddWithValue("$platform", (object?)request.Platform?.ToString().ToLowerInvariant() ?? DBNull.Value);
        command.Parameters.AddWithValue("$activity", request.Activity);
        var page = await PageAsync(command, request, cursor, reader => new PersonMetrics
        {
            Person = JsonSerializer.Deserialize<Person>(reader.GetString(reader.GetOrdinal("json")), ModelJson.Options)!,
            Plays = ReportingMetrics.Number(reader, "plays"),
            NativeHistoryPlays = ReportingMetrics.Number(reader, "native"),
            ProviderPlayCount = reader["provider"] is DBNull ? null : ReportingMetrics.Number(reader, "provider"),
            WatchTime = ReportingMetrics.Watch(reader, true),
            UniqueTitles = ReportingMetrics.Number(reader, "unique_titles"),
            LastPlayedAt = ReportingMetrics.Last(reader, "last")
        }, cancellationToken).ConfigureAwait(false);
        var enriched = new List<PersonMetrics>();
        foreach (var person in page.Items)
        {
            enriched.Add(await EnrichPersonAsync(connection, transaction, person, request, cursor, cancellationToken).ConfigureAwait(false));
        }

        return page with
        {
            Items = [.. enriched]
        };
    }

    /// <inheritdoc />
    public Task<CursorPage<PersonWatchActivity>> ActivityAsync(string personId, ListingRequest request, CancellationToken cancellationToken = default) =>
        ReadActivityAsync(personId, request, null, cancellationToken);

    /// <inheritdoc />
    public Task<CursorPage<PersonWatchActivity>> ActivityForSourcesAsync(string personId, ListingRequest request, string[] sourceItemIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sourceItemIds);
        if (sourceItemIds.Length is < 1 or > 200 || string.IsNullOrWhiteSpace(request.TitleKey) ||
            sourceItemIds.Any(id => string.IsNullOrWhiteSpace(id) || id.Length > 300))
        {
            throw new ReportingException("Choose a title and between 1 and 200 exact episode sources.");
        }
        return ReadActivityAsync(personId, request, sourceItemIds.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(), cancellationToken);
    }

    private async Task<CursorPage<PersonWatchActivity>> ReadActivityAsync(string personId, ListingRequest request, string[]? sourceItemIds,
        CancellationToken cancellationToken)
    {
        var scope = "activity:" + personId + (sourceItemIds is null ? "" : ":" + JsonSerializer.Serialize(sourceItemIds));
        var cursor = new ListingCursor(request, scope, [new("started", true), new("id")]);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = ReportingDb.Command(connection, null, "");
        var sourceFilter = await ReportingActivityScope.PredicateAsync(connection, command, request, sourceItemIds, cancellationToken).ConfigureAwait(false);
        command.CommandText = $"""
            SELECT e.*,e.started AS seek0,e.id AS seek1,
              s.json source,t.json title_json,json_extract(c.json,'$.kind') provider,json_extract(m.json,'$.kind') media_server
            FROM reporting_events e LEFT JOIN documents s ON s.type='SourceItem' AND json_extract(s.json,'$.connectionId')=e.server AND json_extract(s.json,'$.externalId')=e.item
            LEFT JOIN reporting_titles t ON t.id=e.title JOIN documents c ON c.type='Connection' AND c.id=e.connection
            JOIN documents m ON m.type='Connection' AND m.id=e.server
            WHERE e.person=$person {(request.TitleKey is null ? "" : "AND e.title=$title")}
              {(request.MediaServerId is null ? "" : "AND e.server=$server")}
              {sourceFilter}
              AND ($all OR e.started>=$since) AND {ActivityPredicate(cursor, command)}
            ORDER BY e.started DESC,e.id LIMIT $limit
            """;
        cursor.AddPeriod(command, request);
        command.Parameters.AddWithValue("$person", personId);
        if (request.TitleKey is not null)
        {
            command.Parameters.AddWithValue("$title", request.TitleKey);
        }
        return await PageAsync(command, request, cursor, reader =>
        {
            var play = JsonSerializer.Deserialize<PlayEvent>((string)reader["json"], ModelJson.Options)!;
            var source = reader["source"] is string json ? JsonSerializer.Deserialize<SourceItem>(json, ModelJson.Options) : null;
            var title = reader["title_json"] is string titleJson ? JsonSerializer.Deserialize<CatalogTitle>(titleJson, ModelJson.Options) : null;
            var historical = play.ContentIdentity;
            var episode = (source?.Kind ?? historical?.Kind) == MediaKind.Episode;
            return new PersonWatchActivity
            {
                Id = play.Id,
                TitleKey = reader["title"] as string,
                SourceItemId = source is { Available: true } ? source.Id : null,
                MediaServerConnectionId = play.MediaServerConnectionId,
                Title = source?.Title ?? (historical?.Title is { Length: > 0 } label ? label : play.Title) ?? title?.Title ?? "Unavailable title",
                SeriesTitle = episode ? source?.SeriesTitle ?? historical?.SeriesTitle ?? title?.Title : null,
                Kind = source?.Kind ?? historical?.Kind ?? title?.Kind,
                SeasonNumber = episode ? source?.SeasonNumber ?? historical?.SeasonNumber : null,
                EpisodeNumber = episode ? source?.EpisodeNumber ?? historical?.EpisodeNumber : null,
                ProgressPercent = play.ProgressPercent is >= 0 and <= 100 ? play.ProgressPercent : null,
                StartedAt = play.StartedAt,
                Provider = Enum.Parse<ProviderKind>((string)reader["provider"], true),
                MediaServer = Enum.Parse<ProviderKind>((string)reader["media_server"], true),
                Evidence = play.Evidence,
                Qualified = ReportingMetrics.Number(reader, "qualified") > 0,
                WatchTime = EventWatch(reader)
            };
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<CursorPage<PreservationTitle>> SearchTitlesAsync(ListingRequest request, CancellationToken cancellationToken = default)
    {
        var cursor = new ListingCursor(request, "title-picker", [new("name"), new("coalesce(year,-1)"), new("id")]);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = ReportingDb.Command(connection, null, "");
        var terms = (request.Search ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var search = new List<string>();
        for (var index = 0; index < terms.Length; index++)
        {
            command.Parameters.AddWithValue("$term" + index, terms[index].ToUpperInvariant());
            search.Add("instr(search,$term" + index + ")>0");
        }
        command.CommandText = $"SELECT *,{cursor.Columns} FROM reporting_titles WHERE {cursor.Predicate(command)} AND {(search.Count == 0 ? "1=1" : string.Join(" AND ", search))} ORDER BY {cursor.OrderBy} LIMIT $limit";
        cursor.AddPeriod(command, request);
        return await PageAsync(command, request, cursor, reader => new PreservationTitle((string)reader["id"],
            JsonSerializer.Deserialize<CatalogTitle>((string)reader["json"], ModelJson.Options)!.Title,
            Enum.Parse<MediaKind>((string)reader["kind"], true), reader["year"] is DBNull ? null : Convert.ToInt32(reader["year"]), true), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<CursorPage<TitleViewerMetrics>> ViewersAsync(string titleKey, ListingRequest request, CancellationToken cancellationToken = default) =>
        ReportingViewers.ReadAsync(connectionString, titleKey, request, cancellationToken);

    /// <inheritdoc />
    public Task<CursorPage<MediaFile>> FilesAsync(string titleKey, string connectionId, ListingRequest request, CancellationToken cancellationToken = default) =>
        ReportingFiles.ReadAsync(connectionString, titleKey, connectionId, request, cancellationToken);

    /// <inheritdoc />
    public Task<bool> ReportIdentitiesVerifiedAsync(string batchId, CancellationToken cancellationToken = default) =>
        ReportingReports.IdentitiesVerifiedAsync(connectionString, batchId, cancellationToken);

    /// <inheritdoc />
    public Task<CursorPage<RecipientReport>> ReportsAsync(string batchId, ListingRequest request, string? personId = null, CancellationToken cancellationToken = default) =>
        ReportingReports.ReadAsync(connectionString, batchId, request, personId, cancellationToken);

    /// <inheritdoc />
    public Task<CursorPage<AdminReportPreview>> AdminReportPreviewsAsync(string batchId, ListingRequest request, CancellationToken cancellationToken = default) =>
        ReportingReports.AdminReadAsync(connectionString, batchId, request, cancellationToken);

    /// <inheritdoc />
    public Task<PreservationTitle[]> ResolveTitlesAsync(string[] keys, CancellationToken cancellationToken = default) =>
        ReportingTitleResolution.ReadAsync(connectionString, keys, cancellationToken);

    /// <inheritdoc />
    public async Task<bool> CanReadArtworkAsync(string key, string? personId, bool administrator, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = ReportingDb.Command(connection, null, """
                                                                        SELECT EXISTS(SELECT 1 FROM reporting_posters WHERE key=$key) OR EXISTS(SELECT 1 FROM reporting_tv_artwork WHERE key=$key) OR EXISTS(
                                                                          SELECT 1 FROM documents u JOIN reporting_accounts a ON a.account=u.id
                                                                          JOIN documents c ON c.type='Connection' AND c.id=a.connection
                                                                          WHERE u.type='ExternalUser' AND json_extract(u.json,'$.avatarImage.key')=$key
                                                                            AND json_extract(c.json,'$.enabled')=1 AND ($admin OR a.person=$person))
                                                                        """, ("$key", key), ("$person", personId), ("$admin", administrator));
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)) != 0;
    }

    /// <inheritdoc />
    public Task<RuleVocabulary> VocabularyAsync(CancellationToken cancellationToken = default) =>
        ReportingVocabulary.ReadAsync(connectionString, cancellationToken);

    /// <inheritdoc />
    public Task<CursorPage<Person>> PersonChoicesAsync(ListingRequest request, CancellationToken cancellationToken = default) =>
        ReportingDirectory.PeopleAsync(connectionString, request, cancellationToken);

    /// <inheritdoc />
    public Task<CursorPage<LinkedAccountChoice>> AccountChoicesAsync(ListingRequest request, CancellationToken cancellationToken = default) =>
        ReportingDirectory.AccountsAsync(connectionString, request, cancellationToken);

    /// <inheritdoc />
    public Task<CursorPage<SyncRun>> SyncHistoryAsync(string? connectionId, SyncRunStatus? status, ListingRequest request, DateTimeOffset notBefore, CancellationToken cancellationToken = default) =>
        ReportingSyncHistory.ReadAsync(connectionString, connectionId, status, request, notBefore, cancellationToken);

    /// <inheritdoc />
    public Task<CursorPersonActivityReport> PersonDetailsAsync(string personId, ListingRequest request, CancellationToken cancellationToken = default) =>
        ReportingPeopleDetails.ReadAsync(this, connectionString, personId, request, cancellationToken);

    /// <inheritdoc />
    public Task<CursorPage<CleanupCandidate>> CleanupAsync(CleanupPolicy policy, ListingRequest request, CancellationToken cancellationToken = default) =>
        ReportingCleanup.ReadAsync(connectionString, policy, request, cancellationToken);

    /// <inheritdoc />
    public Task<DashboardMetrics> DashboardAsync(int? days, string? personId, bool administrator, CancellationToken cancellationToken = default) =>
        ReportingDashboard.ReadAsync(connectionString, days, personId, administrator, cancellationToken);

    private static ListingOrder[] TitleOrder(string? sort) => sort switch
    {
        "least" => [new("recorded"), new("coalesce(provider,-1)"), new("id")],
        "lastPlayed" => [new("last"), new("id")],
        "size" => [new("coalesce(size,-1)", true), new("id")],
        "added" => [new("coalesce(added,-1e100)", true), new("id")],
        "title" => [new("name"), new("id")],
        null or "popular" or "most" => [new("recorded", true), new("coalesce(provider,-1)", true), new("id")],
        _ => throw new ReportingException("Choose a valid library sort.")
    };

    internal static async Task<CursorPage<TitleMetrics>> TitlesPageAsync(SqliteConnection connection, SqliteTransaction transaction,
        ListingRequest request, ListingCursor cursor, CancellationToken ct)
    {
        await using var command = ReportingDb.Command(connection, transaction, "");
        command.CommandText = "WITH " + ReportingSql.Period + ReportingSql.Titles + $"""
            SELECT *,{cursor.Columns} FROM metrics WHERE {cursor.Predicate(command)} AND ($search='' OR instr(name,$search)>0)
            AND ($kind='' OR kind=$kind) ORDER BY {cursor.OrderBy} LIMIT $limit
            """;
        cursor.AddPeriod(command, request);
        command.Parameters.AddWithValue("$search", request.Search?.Trim().ToUpperInvariant() ?? "");
        command.Parameters.AddWithValue("$kind", request.Kind?.ToLowerInvariant() ?? "");
        var page = await PageAsync(command, request, cursor, ReadTitle, ct).ConfigureAwait(false);
        var connections = (await ReportingDb.ReadAsync<Connection>(connection, transaction,
            "SELECT json FROM documents WHERE type='Connection'", ct).ConfigureAwait(false)).ToDictionary(c => c.Id);
        foreach (var metric in page.Items)
        {
            metric.ProtectionReasons = await ReportingDb.KeysAsync(connection, transaction, """
                SELECT json_extract(d.json,'$.name') FROM reporting_protections p JOIN documents d ON d.type='Protection' AND d.id=p.rule
                WHERE p.title=$id AND (json_extract(d.json,'$.expiresAt') IS NULL OR julianday(json_extract(d.json,'$.expiresAt'))>$now) ORDER BY d.id
                """, ct, ("$id", metric.Item.Key), ("$now", ReportingDb.Date(cursor.AsOf))).ConfigureAwait(false);
        }
        return page with
        {
            Items =
            [
                .. page.Items.Select(metric => metric with
                {
                    HistoryReliable = metric.Item.Sources.All(source => connections.TryGetValue(source.ConnectionId, out var c) && c.Error is null &&
                                                                        c.LastSuccessfulSync is not null && c.HistoryReliableSince <= cursor.AsOf.AddDays(-365))
                })
            ]
        };
    }

    internal static TitleMetrics ReadTitle(SqliteDataReader reader) => new()
    {
        Item = JsonSerializer.Deserialize<CatalogTitle>((string)reader["json"], ModelJson.Options)!,
        Plays = ReportingMetrics.Number(reader, "plays"),
        NativeHistoryPlays = ReportingMetrics.Number(reader, "native"),
        ProviderPlayCount = reader["provider"] is DBNull ? null : ReportingMetrics.Number(reader, "provider"),
        WatchTime = ReportingMetrics.Watch(reader),
        UniqueViewers = ReportingMetrics.Number(reader, "viewers"),
        Completions = ReportingMetrics.Number(reader, "completions"),
        LastPlayedAt = ReportingMetrics.Last(reader, "last"),
        HasResumePosition = ReportingMetrics.Number(reader, "resume") > 0
    };

    private static async Task<PersonMetrics> EnrichPersonAsync(SqliteConnection connection, SqliteTransaction transaction, PersonMetrics person,
        ListingRequest request, ListingCursor cursor, CancellationToken ct)
    {
        var accounts = await ReportingDb.ReadAsync<ExternalUser>(connection, transaction, """
            SELECT DISTINCT u.json FROM reporting_accounts a JOIN documents u ON u.type='ExternalUser' AND u.id=a.account WHERE a.person=$id ORDER BY u.id
            """, ct, ("$id", person.Person.Id)).ConfigureAwait(false);
        await using var favorites = ReportingDb.Command(connection, transaction, "WITH " + ReportingSql.ScopedPeriod(" AND person=$person") + """
                                                                                                                                              , watched AS (SELECT p.title,sum(records) count FROM period p JOIN reporting_titles t ON t.id=p.title WHERE p.person=$person GROUP BY p.title),
                                                                                                                                              favorites AS (
                                                                                                                                                SELECT title,count FROM watched UNION ALL
                                                                                                                                                SELECT c.title,sum(c.plays) FROM reporting_counters c JOIN reporting_titles t ON t.id=c.title
                                                                                                                                                WHERE NOT EXISTS(SELECT 1 FROM watched) AND c.person=$person AND c.enabled=1 AND c.plays>0 GROUP BY c.title
                                                                                                                                              ), ranked AS (SELECT t.json,t.kind,row_number() OVER(PARTITION BY t.kind ORDER BY f.count DESC,t.id) rank FROM favorites f JOIN reporting_titles t ON t.id=f.title)
                                                                                                                                              SELECT json,kind,(SELECT count(*) FROM watched) watched FROM ranked WHERE rank=1
                                                                                                                                              """);
        cursor.AddPeriod(favorites, request);
        favorites.Parameters.AddWithValue("$person", person.Person.Id);
        string? movie = null, series = null;
        var fromEvents = false;
        await using (var reader = await favorites.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var title = JsonSerializer.Deserialize<CatalogTitle>(reader.GetString(0), ModelJson.Options)!;
                if (title.Kind == MediaKind.Movie)
                {
                    movie = title.Title;
                }
                else
                {
                    series = title.Title;
                }

                fromEvents |= Convert.ToInt32(reader["watched"]) > 0;
            }
        }
        return person with
        {
            Accounts = accounts,
            FavoriteMovie = movie,
            FavoriteSeries = series,
            FavoriteBasis = movie is null && series is null ? "awaiting watch history" : !fromEvents ? "provider counters (all time)" :
                person.Plays == 0 && person.NativeHistoryPlays > 0 ? "native watch records" : "recorded sessions"
        };
    }

    private static string ActivityPredicate(ListingCursor cursor, SqliteCommand command) => cursor.Predicate(command)
        .Replace("started", "e.started", StringComparison.Ordinal).Replace("id", "e.id", StringComparison.Ordinal);

    internal static WatchTimeMetrics EventWatch(SqliteDataReader reader)
    {
        var known = ReportingMetrics.Hours(reader, "known");
        var runtime = ReportingMetrics.Hours(reader, "runtime");
        var activity = ReportingMetrics.Hours(reader, "activity");
        return new WatchTimeMetrics
        {
            Hours = known ?? runtime ?? activity,
            KnownHours = known,
            EstimatedHours = runtime ?? activity,
            EstimatedPlays = runtime.HasValue || activity.HasValue ? 1 : 0,
            ActivityEstimatedHours = activity,
            ActivityEstimatedPlays = activity.HasValue ? 1 : 0,
            MissingDurationPlays = ReportingMetrics.Number(reader, "missing"),
            Source = known.HasValue ? "Measured sessions" : runtime.HasValue ? "Runtime estimates (full viewing assumed)" :
                activity.HasValue ? "Jellyfin playback activity estimates (elapsed time; includes pauses)" : "Duration unavailable"
        };
    }

    internal static async Task<CursorPage<T>> PageAsync<T>(SqliteCommand command, ListingRequest request, ListingCursor cursor,
        Func<SqliteDataReader, T> map, CancellationToken ct)
    {
        var items = new List<T>(request.PageSize);
        object[]? boundary = null;
        var more = false;
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            if (items.Count == request.PageSize)
            {
                more = true;
                break;
            }
            items.Add(map(reader));
            boundary = cursor.Boundary(reader);
        }
        return new([.. items], more, more ? cursor.Encode(boundary!) : null, request.PageSize);
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        var connection = new SqliteConnection(connectionString);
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
