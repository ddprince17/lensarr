using System.Text.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Storage.Sqlite;

internal static class ReportingTvDiscovery
{
    internal static async Task<TvDiscoveryPage> ReadAsync(SqliteConnection connection, SqliteTransaction transaction, string view,
        ListingRequest request, CleanupPolicy? policy, CancellationToken ct, string? exactSeason = null)
    {
        using var discoveryActivity = ReportingActivity.Source.StartActivity("reporting.tv-discovery");
        if (view is not ("grouped" or "movies" or "series" or "seasons" or "episodes") || request.Kind is not (null or "" or "movie" or "series"))
        {
            throw new ReportingException("Choose grouped, movies, series, seasons or episodes and an optional movie/series type.");
        }
        if (policy is not null)
        {
            CleanupService.Validate(policy);
            if (request.Days is not null)
            {
                throw new ReportingException("Cleanup uses all retained playback evidence.");
            }
        }
        var parsed = TvSearchParser.Parse(request.Search);
        var selectedSeason = Season(exactSeason ?? request.Season);
        var revision = await ReportingTvCatalog.RevisionAsync(connection, transaction, ct).ConfigureAwait(false);
        ListingOrder[] identity = [new("root_name"), new("root"), new("level"), new("season"), new("episode"), new("id")];
        var order = request.Sort switch
        {
            null or "title" => identity,
            "recent" => [new ListingOrder("last", true), .. identity],
            "most" => [new ListingOrder("recorded", true), .. identity],
            "least" => [new ListingOrder("recorded"), .. identity],
            _ => throw new ReportingException("Choose title, recent, most or least ordering.")
        };
        var cursor = ReportingTvCursor.Create(request, "discover:" + view + ":" + selectedSeason + ":" + JsonSerializer.Serialize(policy, ModelJson.Options), order, revision);
        var search = await ReportingTvSearch.ExpressionsAsync(connection, transaction, parsed, ct).ConfigureAwait(false);
        await using var readiness = policy is null ? null : new PreparedCleanupReadiness(connection, transaction);
        if (readiness is not null)
        {
            ReportingTvPolicy.Configure(connection, policy!, cursor.AsOf);
            using var preparationActivity = ReportingActivity.Source.StartActivity("reporting.tv-discovery.readiness");
            await readiness.PrepareAsync(ScopeCte("reporting_tv_discovery", view, request, parsed, false, keysOnly: true),
                command => Parameters(command, request, policy, parsed, selectedSeason, search), ct,
                useUnfilteredCatalogFacts: policy!.LibraryIds.Length == 0).ConfigureAwait(false);
        }
        var source = policy is null ? "reporting_tv_discovery" : PreparedCleanupReadiness.Table;
        var cte = ScopeCte(source, view, request, parsed, policy is not null, policy is not null);
        await using var command = ReportingDb.Command(connection, transaction, "");
        command.CommandText = cte + $" SELECT *,{cursor.Columns} FROM visible WHERE {cursor.Predicate(command)} ORDER BY {cursor.OrderBy} LIMIT $limit";
        Parameters(command, request, policy, parsed, selectedSeason, search);
        command.Parameters.AddWithValue("$limit", request.PageSize + 1);
        var page = await MeasureAsync("page", () => SqliteReportingQueries.PageAsync(command, request, cursor, ReportingTvScopeMetadata.Read, ct)).ConfigureAwait(false);
        await using var count = ReportingDb.Command(connection, transaction, cte + " SELECT count(*) FROM visible");
        Parameters(count, request, policy, parsed, selectedSeason, search);
        var total = Convert.ToInt64(await MeasureAsync("count", () => count.ExecuteScalarAsync(ct)).ConfigureAwait(false));
        if (readiness is not null && page.Items.Any(row => row.Kind is "series" or "season"))
        {
            using var childActivity = ReportingActivity.Source.StartActivity("reporting.tv-discovery.readiness.children");
            await readiness.PrepareDescendantsAsync(JsonSerializer.Serialize(page.Items.Select(row => row.Key)), ct,
                ("$libraries", JsonSerializer.Serialize(policy!.LibraryIds))).ConfigureAwait(false);
        }
        var contexts = await MeasureAsync("context", () => ReportingTvScopeMetadata.ContextAsync(connection, transaction, page.Items, ct)).ConfigureAwait(false);
        var metrics = await MeasureAsync("metrics", () => ReportingTvScopeMetadata.MetricsAsync(connection, transaction, page.Items, request, policy, cursor, ct)).ConfigureAwait(false);
        var rootRows = contexts.Values.Where(row => row.Key == row.Root).ToArray();
        var rootMetrics = await MeasureAsync("root-metrics", () => ReportingTvScopeMetadata.MetricsAsync(connection, transaction, rootRows, request with { SourceItemId = null }, policy, cursor, ct)).ConfigureAwait(false);
        var eligibility = policy is null
            ? page.Items.ToDictionary(row => row.Key, _ => new CleanupEligibility())
            : await MeasureAsync("eligibility", () => ReportingTvPolicy.ReadPreparedAsync(connection, transaction, page.Items, contexts, ct)).ConfigureAwait(false);
        var artwork = await MeasureAsync("artwork", () => ReportingTvArtwork.ReadAsync(connection, transaction, page.Items, ct)).ConfigureAwait(false);
        var counts = await MeasureAsync("counts", () => ReportingTvScopeMetadata.CountsAsync(connection, transaction, page.Items, request, policy, ct)).ConfigureAwait(false);
        var prepared = policy is null ? [] : await MeasureAsync("proof", () => PreparedCleanupPage.ReadAsync(connection, transaction, page.Items,
            metrics, rootMetrics, eligibility, policy, ct)).ConfigureAwait(false);
        var hits = page.Items.Select(row =>
        {
            var count = counts[row.Key];
            var reason = row.Key == row.Root ? null : !count.Known ? "numbering-unavailable" :
                count.Sources > CleanupScopes.EpisodeLimit || count.Episodes > CleanupScopes.EpisodeLimit ? "selection-limit" : null;
            return new TvDiscoveryHit
            {
                Key = row.Key,
                Kind = row.Kind,
                RootKey = row.Root,
                SeasonNumber = row.Item.SeasonNumber,
                EpisodeNumber = row.Item.EpisodeNumber,
                Title = row.Item.Title,
                DisplayTitle = row.DisplayTitle,
                Item = metrics[row.Key],
                Root = rootMetrics[row.Root],
                Path = ReportingTvScopeMetadata.Parents(row, contexts)
                    .Select(context => context with { Artwork = artwork.GetValueOrDefault(context.Key) ?? new() }).ToArray(),
                Artwork = artwork.GetValueOrDefault(row.Key) ?? new(),
                Eligibility = eligibility[row.Key],
                CanReview = policy is null ? reason is null : prepared[row.Key].Complete,
                CanReviewReason = reason ?? (policy is not null && !prepared[row.Key].Complete ? "scope-not-ready" : null),
                PreparedSelection = policy is null ? null : prepared[row.Key],
                EpisodeCount = count.Episodes,
                SourceCount = count.Sources
            };
        }).ToArray();
        return new(hits, page.HasMore, ReportingTvCursor.Encode(page.NextCursor, revision), page.PageSize, total, revision);
    }

    internal static string ScopeCte(string source, string view, ListingRequest request, TvSearchQuery parsed,
        bool cleanup, bool candidatesOnly = false, bool keysOnly = false)
    {
        var matchColumns = keysOnly ? "n.id,n.root,n.parent,n.kind,n.level,n.season,n.episode" : "n.*";
        var candidateColumns = keysOnly ? "n.id,n.root,n.parent" : "n.*";
        var matching = (candidatesOnly ? "n.candidate=1 AND " : "") + (request.TitleKey is null ? "" : "n.root=$root AND ") + (parsed.HasTerms ? "n.rowid IN (SELECT rowid FROM reporting_tv_discovery_search WHERE reporting_tv_discovery_search MATCH $match)" : "1=1");
        // The grouped root veto revisits direct hits. Materialize that bounded search set
        // once per statement instead of correlating another scan of the prepared catalog.
        var groupedMatches = view == "grouped" && parsed.HasTerms && parsed.SeasonNumber is null && parsed.EpisodeNumber is null;
        return "WITH matches AS " + (groupedMatches ? "MATERIALIZED " : "") + "(SELECT n.rowid hit_rowid," + matchColumns + " FROM " + source + " n WHERE " + matching + "), visible AS (SELECT " + candidateColumns + " FROM matches n WHERE " +
            View(view, parsed) + """
              AND ($kind IS NULL OR $kind='' OR $kind='movie' AND n.kind='movie' OR $kind='series' AND n.kind<>'movie')
              AND ($root IS NULL OR n.root=$root)
              AND ($selectedSeason IS NULL OR $season IS NULL OR $selectedSeason=$season)
              AND ($selectedSeason IS NULL OR n.level>0 AND n.season=$selectedSeason OR n.level=0 AND n.kind='series' AND EXISTS(
                SELECT 1 FROM reporting_tv_discovery child WHERE child.root=n.root AND child.kind='season' AND child.season=$selectedSeason))
              AND ($season IS NULL OR n.season=$season OR n.level=0 AND EXISTS(
                SELECT 1 FROM reporting_tv_discovery child WHERE child.root=n.root AND child.kind='season' AND child.season=$season))
              AND ($episode IS NULL OR n.episode=$episode OR n.level=0 AND EXISTS(
                SELECT 1 FROM reporting_tv_discovery child WHERE child.root=n.root AND child.kind='episode' AND child.season=$season AND child.episode=$episode))
              AND (($source IS NULL AND $server IS NULL AND $libraries='[]') OR EXISTS(
                SELECT 1 FROM reporting_tv_sources s WHERE s.root=n.root
                  AND (n.level=0 OR EXISTS(SELECT 1 FROM reporting_tv_members m WHERE m.node=n.id AND m.source=s.id))
                  AND ($source IS NULL OR s.id=$source) AND ($server IS NULL OR s.connection=$server)
                  AND ($selectedSeason IS NULL OR s.season=$selectedSeason) AND ($season IS NULL OR s.season=$season)
                  AND ($episode IS NULL OR s.episode=$episode)
                  AND ($libraries='[]' OR s.library IN (SELECT value FROM json_each($libraries))))
                OR n.level=0 AND $source IS NULL AND $selectedSeason IS NULL AND $season IS NULL AND $episode IS NULL
                  AND EXISTS(SELECT 1 FROM reporting_tv_root_sources s WHERE s.root=n.root
                  AND ($server IS NULL OR s.connection=$server) AND ($libraries='[]' OR s.library IN (SELECT value FROM json_each($libraries)))))
            """ + (cleanup && !request.ShowBlocked ?
                $" AND {ReportingTvPolicy.Visible("n")} AND (n.own_flags=0 OR n.kind IN ('series','season')) AND n.inventory_flags=0" : "") + ")";
    }

    private static async Task<T> MeasureAsync<T>(string phase, Func<Task<T>> read)
    {
        using var activity = ReportingActivity.Source.StartActivity("reporting.tv-discovery." + phase);
        return await read().ConfigureAwait(false);
    }

    private static string View(string view, TvSearchQuery query) => view switch
    {
        "movies" => "n.kind='movie'",
        "series" => "n.kind='series'",
        "seasons" => "n.kind='season'",
        "episodes" => "n.kind='episode'",
        _ when query.EpisodeNumber is not null => "n.kind='episode'",
        _ when query.SeasonNumber is not null => "n.kind='season'",
        _ when !query.HasTerms => "n.level=0",
        _ => """
            (n.level=0 OR n.hit_rowid IN (SELECT rowid FROM reporting_tv_discovery_search WHERE reporting_tv_discovery_search MATCH $own)
              AND NOT EXISTS(SELECT 1 FROM matches root WHERE root.level=0 AND root.root=n.root))
            """
    };

    internal static void Parameters(SqliteCommand command, ListingRequest request, CleanupPolicy? policy, TvSearchQuery query,
        int? selectedSeason, (string Full, string Own) search)
    {
        command.Parameters.AddWithValue("$match", search.Full);
        command.Parameters.AddWithValue("$own", search.Own);
        command.Parameters.AddWithValue("$kind", (object?)request.Kind ?? DBNull.Value);
        command.Parameters.AddWithValue("$source", (object?)request.SourceItemId ?? DBNull.Value);
        command.Parameters.AddWithValue("$root", (object?)request.TitleKey ?? DBNull.Value);
        command.Parameters.AddWithValue("$server", (object?)request.MediaServerId ?? DBNull.Value);
        command.Parameters.AddWithValue("$libraries", JsonSerializer.Serialize(policy?.LibraryIds ?? []));
        command.Parameters.AddWithValue("$season", (object?)query.SeasonNumber ?? DBNull.Value);
        command.Parameters.AddWithValue("$selectedSeason", (object?)selectedSeason ?? DBNull.Value);
        command.Parameters.AddWithValue("$episode", (object?)query.EpisodeNumber ?? DBNull.Value);
    }

    private static int? Season(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }
        value = value.Trim();
        if (value.Equals("unknown", StringComparison.OrdinalIgnoreCase))
        {
            return -1;
        }
        if (int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var season) && season >= 0)
        {
            return season;
        }
        throw new ReportingException("Choose a nonnegative season or unknown.");
    }
}
