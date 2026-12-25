using System.Net;
using System.Text.Json;
using DavidHome.Lensarr.Models;
using Microsoft.Extensions.Logging;
using DavidHome.Lensarr.Contracts;

namespace DavidHome.Lensarr.Integrations.Jellyfin;

/// <summary>Imports Jellyfin catalog, user counters, live sessions and optional Playback Reporting history.</summary>
/// <param name="http">Bounded provider HTTP transport with configured authentication.</param>
/// <param name="logger">Reports optional provider failures with their exception details.</param>
/// <param name="diagnostics">Removes provider credentials before logging.</param>
/// <param name="progress">Optional active import progress observer.</param>
public sealed class JellyfinConnector(PlatformHttp http, ILogger<JellyfinConnector> logger, IExceptionDiagnostics diagnostics,
    IProgress<ProviderReadProgress>? progress = null) : PlatformConnector(http)
{
    private readonly ILogger<JellyfinConnector> _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    private readonly IExceptionDiagnostics _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
    private readonly JellyfinItemReader _items = new(http);
    private readonly JellyfinActivityReader _activity = new(http);
    private const int ImportConcurrency = 4;
    private const int PlaybackHistoryVersion = 1;

    /// <inheritdoc />
    public override ProviderKind Kind => ProviderKind.Jellyfin;

    /// <inheritdoc />
    public override async Task<ProbeResult> ProbeAsync(Connection c, CancellationToken ct)
    {
        var info = await Http.GetAsync<JellyfinSystemInfo>(c, "System/Info", ct).ConfigureAwait(false);
        var libraries = await Http.GetAsync<JellyfinVirtualFolder?[]>(c, "Library/VirtualFolders", ct).ConfigureAwait(false);
        return new ProbeResult(ProviderJson.RequiredId(info.Id, "Id"), info.Version,
            [
                .. libraries.Select(x => x ?? throw new ReportingException("Unsupported Jellyfin library entry.", 502))
                    .Where(x => JellyfinMediaTypes.Catalog(x.CollectionType).Length > 0)
                    .Select(x => new LibraryInfo(Guid.TryParse(x.ItemId, out var id) ? id.ToString("N") : ProviderJson.RequiredId(x.ItemId, "ItemId"), x.Name ?? "",
                        x.CollectionType ?? ""))
            ],
            ["Jellyfin counters can be edited and do not establish historical viewing hours."]);
    }

    /// <inheritdoc />
    public override async Task<ConnectorSnapshot> ReadAsync(Connection c, DateTimeOffset? since, CancellationToken ct)
    {
        progress?.Report(new ProviderReadProgress(c.Id, SyncPhase.ReadingCatalog));
        var probe = await ProbeAsync(c, ct).ConfigureAwait(false);
        var libraries = probe.Libraries.Where(x => c.LibraryIds.Length == 0 || c.LibraryIds.Contains(x.Id)).ToArray();
        using var userDoc = await Http.GetAsync(c, "Users", ct).ConfigureAwait(false);
        if (userDoc.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new ReportingException("Unsupported Jellyfin user response.", 502);
        }
        var users = userDoc.RootElement.Elements().Select(row =>
        {
            var id = row.GuidText("Id");
            var tag = row.Text("PrimaryImageTag");
            return new ExternalUser
            {
                Id = Id(c.Id, id),
                ConnectionId = c.Id,
                ExternalId = id,
                MediaServerUserId = id,
                Name = row.Text("Name"),
                Avatar = tag.Length > 0 ? ArtworkReference.From($"Users/{E(id)}/Images/Primary?tag={E(tag)}", tag) : null
            };
        }).ToList();
        var items = new List<SourceItem>();
        foreach (var library in libraries)
        {
            var seasonArt = new Dictionary<string, ArtworkReference>();
            await foreach (var row in _items.ReadAsync(c, library.Id, null, JellyfinMediaTypes.Catalog(library.Type), ct,
                count => progress?.Report(new ProviderReadProgress(c.Id, CatalogRows: count, Pages: 1))).ConfigureAwait(false))
            {
                if (JellyfinMediaTypes.IsBoxSet(row.Text("Type")))
                {
                    // The provider may ignore its type filter; never turn a virtual collection into a movie/file.
                    continue;
                }
                if (row.Text("Type") == "Season")
                {
                    var seasonId = row.GuidText("Id");
                    var tag = row.Get("ImageTags").Text("Primary");
                    if (seasonId.Length > 0 && tag.Length > 0)
                    {
                        seasonArt[seasonId] = ArtworkReference.From($"Items/{E(seasonId)}/Images/Primary?tag={E(tag)}&maxWidth=600&quality=85", tag)!;
                    }
                }
                else
                {
                    items.Add(ParseItem(c, library, row));
                }
            }
            foreach (var item in items.Where(item => item.LibraryId == library.Id && item.Kind == MediaKind.Episode && item.SeasonExternalId is not null))
            {
                item.SeasonPoster = seasonArt.GetValueOrDefault(item.SeasonExternalId!);
            }
        }
        progress?.Report(new ProviderReadProgress(c.Id, SyncPhase.ReadingCounters));
        var counters = await ReadCountersAsync(c, libraries, users, ct).ConfigureAwait(false);
        progress?.Report(new ProviderReadProgress(c.Id, SyncPhase.ReadingHistory));
        var history = await ReadPlaybackHistoryAsync(c, libraries, since, ct).ConfigureAwait(false);
        progress?.Report(new ProviderReadProgress(c.Id, SyncPhase.ReadingActivity));
        JellyfinActivityHistory activity;
        try
        {
            activity = await _activity.ReadAsync(c, since, items, ct).ConfigureAwait(false);
        }
        catch (PlatformResponseException exception) when (exception.ProviderStatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
        {
            _logger.LogWarning(_diagnostics.Sanitize(exception, c), "Jellyfin native playback activity is unavailable for connection {ConnectionId}.", c.Id);
            activity = new JellyfinActivityHistory([], false,
                "Native playback activity is unavailable. Use a Jellyfin administrator API key with activity-log access. Previously imported evidence is retained.");
        }
        var warnings = new List<string>(probe.Warnings);
        warnings.Add(activity.Warning);
        if (history.Warning is not null)
        {
            warnings.Add(history.Warning);
        }
        return new ConnectorSnapshot
        {
            Probe = probe,
            Items = items,
            Users = users,
            LibraryAccess = userDoc.RootElement.Elements().Select(row => JellyfinLibraryAccess.Read(c, row, probe)).ToList(),
            LibraryAccessComplete = true,
            Counters = counters,
            Events = [.. history.Events, .. activity.Events],
            CatalogComplete = true,
            DetailedHistoryFrom = history.DetailedFrom,
            PlaybackHistoryVersion = history.DetailedFrom.HasValue ? PlaybackHistoryVersion : null,
            ActivityHistoryVersion = activity.Imported ? JellyfinActivityReader.HistoryVersion : null,
            Warnings = [.. warnings]
        };
    }

    private async Task<List<UsageCounter>> ReadCountersAsync(Connection c, LibraryInfo[] libraries, List<ExternalUser> users, CancellationToken ct)
    {
        var work = libraries.SelectMany(library => users.Select(user => (Library: library, UserId: user.ExternalId))).ToArray();
        var results = new List<UsageCounter>[work.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0, work.Length),
            new ParallelOptions { MaxDegreeOfParallelism = ImportConcurrency, CancellationToken = ct }, async (index, token) =>
            {
                var job = work[index];
                var counters = new List<UsageCounter>();
                await foreach (var row in _items.ReadAsync(c, job.Library.Id, job.UserId, JellyfinMediaTypes.Playable(job.Library.Type), token,
                    count => progress?.Report(new ProviderReadProgress(c.Id, CounterRows: count, Pages: 1))).ConfigureAwait(false))
                {
                    if (row.Text("Type") is "Movie" or "Episode")
                    {
                        counters.Add(ParseCounter(c, job.UserId, row));
                    }
                }
                results[index] = counters;
            }).ConfigureAwait(false);
        // Keep the original library/user order even when independent requests finish out of order.
        return [.. results.SelectMany(rows => rows)];
    }

    private static UsageCounter ParseCounter(Connection c, string userId, JsonElement row)
    {
        var data = row.Get("UserData");
        var externalId = row.GuidText("Id");
        return new UsageCounter
        {
            Id = Id(c.Id, "counter", externalId, userId),
            ConnectionId = c.Id,
            ExternalItemId = externalId,
            ProviderItemKey = data.Text("Key") is { Length: > 0 } key ? key : null,
            ExternalUserId = userId,
            PlayCount = data.Int("PlayCount"),
            LastPlayedAt = data.Date("LastPlayedDate"),
            HasResumePosition = data.Number("PlaybackPositionTicks") > 0,
            ObservedAt = DateTimeOffset.UtcNow
        };
    }

    private async Task<(List<PlayEvent> Events, DateTimeOffset? DetailedFrom, string? Warning)> ReadPlaybackHistoryAsync(
        Connection c, LibraryInfo[] libraries, DateTimeOffset? since, CancellationToken ct)
    {
        var filter = JellyfinMediaTypes.Filter(libraries.SelectMany(library => JellyfinMediaTypes.Playable(library.Type)));
        // A server can retain movie/episode history after its final supported library has been removed.
        if (filter.Length == 0 && c.LibraryIds.Length == 0)
        {
            filter = JellyfinMediaTypes.Filter(JellyfinMediaTypes.Playable(null));
        }
        if (!c.ImportPlaybackReporting || filter.Length == 0)
        {
            return ([], null, null);
        }
        var now = DateTimeOffset.UtcNow;
        // Older successful imports used a filter that returned no records. Backfill once before trusting their checkpoint.
        var checkpoint = c.PlaybackHistoryVersion >= PlaybackHistoryVersion ? since : null;
        var start = checkpoint ?? now.AddDays(-c.HistoryImportDays);
        var days = Math.Clamp((int)(now - start).TotalDays + 2, 1, c.HistoryImportDays + 2);
        using var activity = await ReadPlaybackActivityAsync(c, days, filter, ct).ConfigureAwait(false);
        if (activity is null)
        {
            return ([], null, "Playback Reporting is not installed. Native playback activity, counters and future session observations remain available.");
        }
        if (activity.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new ReportingException("Unsupported Playback Reporting activity response.", 502);
        }
        var work = new List<(string UserId, string Date)>();
        foreach (var user in activity.RootElement.Elements().Where(x => x.Text("user_id") != "labels_user"))
        {
            var usage = user.Get("user_usage");
            if (usage.ValueKind != JsonValueKind.Object)
            {
                throw new ReportingException("Unsupported Jellyfin Playback Reporting response.", 502);
            }
            work.AddRange(usage.EnumerateObject().Where(x => x.Value.TryGetInt64(out var count) && count > 0)
                .Select(date => (user.GuidText("user_id"), date.Name)));
        }
        var results = new List<PlayEvent>[work.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, work.Count),
            new ParallelOptions { MaxDegreeOfParallelism = ImportConcurrency, CancellationToken = ct }, async (index, token) =>
            {
                var job = work[index];
                using var records = await Http.GetAsync(c,
                    $"user_usage_stats/{E(job.UserId)}/{E(job.Date)}/GetItems?filter={filter}&timezoneOffset=0", token).ConfigureAwait(false);
                if (records.RootElement.ValueKind != JsonValueKind.Array)
                {
                    throw new ReportingException("Unsupported Playback Reporting items response; the previous history is preserved.", 502);
                }
                results[index] = [.. records.RootElement.Elements().Select(row => ParsePlayEvent(c, job.UserId, job.Date, row))];
            }).ConfigureAwait(false);
        return ([.. results.SelectMany(rows => rows)], now.AddDays(-days), null);
    }

    private static PlayEvent ParsePlayEvent(Connection c, string userId, string date, JsonElement row)
    {
        var eventId = row.RequiredId("RowId");
        var rawTime = row.Text("Time");
        var playedAt = JellyfinPlaybackTimestamp.Parse(date, rawTime);
        return new PlayEvent
        {
            Id = Id(c.Id, "plugin", eventId),
            ConnectionId = c.Id,
            MediaServerConnectionId = c.Id,
            ExternalEventId = "plugin:" + eventId,
            ExternalItemId = row.GuidText("Id"),
            ExternalUserId = userId,
            StartedAt = playedAt,
            ActiveSeconds = row.Number("Duration"),
            Evidence = EvidenceKind.DetailedSession,
            Title = row.Text("Name")
        };
    }

    private async Task<JsonDocument?> ReadPlaybackActivityAsync(Connection c, int days, string filter, CancellationToken ct)
    {
        try
        {
            return await Http.GetAsync(c,
                $"user_usage_stats/PlayActivity?days={days}&dataType=count&filter={filter}&timezoneOffset=0", ct).ConfigureAwait(false);
        }
        catch (PlatformResponseException ex) when (ex.ProviderStatusCode == HttpStatusCode.NotFound)
        {
            _logger.LogInformation(_diagnostics.Sanitize(ex, c), "Playback Reporting is unavailable for Jellyfin connection {ConnectionId}; native activity and counters remain available.", c.Id);
            return null;
        }
    }

    /// <summary>Normalizes one provider catalog row while preserving source dates and unknown file sizes.</summary>
    /// <param name="c">The configured source connection with its upstream identity and credentials.</param>
    /// <param name="library">The provider-scoped library containing this catalog item.</param>
    /// <param name="row">A provider catalog JSON row, retaining metadata provenance and unknown sizes.</param>
    /// <returns>Normalizes one provider catalog row while preserving source dates and unknown file sizes.</returns>
    public static SourceItem ParseItem(Connection c, LibraryInfo library, JsonElement row)
    {
        if (JellyfinMediaTypes.IsBoxSet(row.Text("Type")))
        {
            throw new ReportingException("Jellyfin box sets are virtual collections, not catalog media items.", 502);
        }
        var id = row.GuidText("Id");
        var providerIds = row.Get("ProviderIds");
        var files = row.Array("MediaSources").Where(x => x.Text("Path").Length > 0)
            .Select(x => new MediaFile(x.Text("Path"), x.Number("Size") is double size ? (long)size : null, x.Text("Name"), x.Text("Id"))).ToList();
        if (files.Count == 0 && row.Text("Type") != "Series" && row.Text("Path").Length > 0)
        {
            files.Add(new MediaFile(row.Text("Path"), null));
        }
        return new SourceItem
        {
            Id = Id(c.Id, id),
            ConnectionId = c.Id,
            ExternalId = id,
            LibraryId = library.Id,
            LibraryName = library.Name,
            Title = row.Text("Name"),
            Kind = row.Text("Type") switch { "Series" => MediaKind.Series, "Episode" => MediaKind.Episode, _ => MediaKind.Movie },
            Year = row.Number("ProductionYear") is double year ? (int)year : null,
            SeriesExternalId = row.GuidText("SeriesId") is { Length: > 0 } series ? series : null,
            SeriesTitle = row.Text("SeriesName"),
            SeasonExternalId = row.GuidText("SeasonId") is { Length: > 0 } seasonId ? seasonId : null,
            SeasonNumber = row.Number("ParentIndexNumber") is double season ? (int)season : null,
            EpisodeNumber = row.Number("IndexNumber") is double episode ? (int)episode : null,
            EpisodeEndNumber = row.Number("IndexNumberEnd") is double end ? (int)end : null,
            ItemDeletionVerified = files.Count == 1 && row.Text("Path").Length > 0 && files[0].Path == row.Text("Path") &&
                row.Array("MediaSources").Count() <= 1 && row.Array("LocalAlternateVersions").Count() == 0 &&
                row.Number("MediaSourceCount") is not > 1 && (files[0].MediaId is null or "" || files[0].MediaId!.Replace("-", "") == id.Replace("-", "")),
            SourceAddedAt = row.Date("DateCreated"),
            ContentRating = row.Text("OfficialRating"),
            Genres = row.Strings("Genres"),
            Tags = row.Strings("Tags"),
            ProviderIds = providerIds.ValueKind == JsonValueKind.Object ? providerIds.EnumerateObject().ToDictionary(x => x.Name.ToLowerInvariant(), x => x.Value.ToString()) : [],
            RuntimeSeconds = row.Number("RunTimeTicks") / 10_000_000,
            Poster = row.Get("ImageTags").Text("Primary") is { Length: > 0 } tag
                ? ArtworkReference.From($"Items/{E(id)}/Images/Primary?tag={E(tag)}&maxWidth=600&quality=85", tag) : null,
            Files = files
        };
    }

    /// <inheritdoc />
    public override async Task<PlaybackObservation[]> ObserveAsync(Connection c, CancellationToken ct)
    {
        using var sessions = await Http.GetAsync(c, "Sessions", ct).ConfigureAwait(false);
        if (sessions.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new ReportingException("Jellyfin returned an invalid playback session list.", 502);
        }
        return
        [
            .. sessions.RootElement.Elements().Where(x => x.Get("NowPlayingItem").Text("Type") is "Movie" or "Episode")
                .Select(x => new PlaybackObservation(x.RequiredId("Id"), x.Get("NowPlayingItem").GuidText("Id"), x.GuidText("UserId"),
                    x.Get("PlayState").Number("PositionTicks") / 10_000_000 ?? 0, x.Get("PlayState").Bool("IsPaused"),
                    x.Get("NowPlayingItem").Number("RunTimeTicks") > 0 ? 100 * x.Get("PlayState").Number("PositionTicks") / x.Get("NowPlayingItem").Number("RunTimeTicks") : null))
        ];
    }

    /// <inheritdoc />
    public override async Task<ActivePlayback[]> ActiveAsync(Connection c, CancellationToken ct) =>
        [.. (await ObserveAsync(c, ct).ConfigureAwait(false)).Select(x => new ActivePlayback(c.Id, x.ExternalItemId, x.ExternalUserId))];

    /// <inheritdoc />
    public override Task DeleteAsync(Connection c, SourceItem item, CancellationToken ct) =>
        Http.SendAsync(c, HttpMethod.Delete, "Items/" + E(item.ExternalId), null, ct);

    /// <inheritdoc />
    public override async Task<ConnectorSnapshot> ReadForDeletionAsync(Connection c, SourceItem item, CancellationToken ct)
    {
        var library = new LibraryInfo(item.LibraryId, item.LibraryName, item.Kind == MediaKind.Movie ? "movies" : "tvshows");
        // The single-item user-library endpoint requires a user identity even for an authenticated API key.
        // Collection IDs retrieve exact metadata without inventing a user; membership is verified independently below.
        using var response = await Http.GetAsync(c, "Items?ids=" + E(item.ExternalId) +
            "&fields=DateCreated,Genres,Tags,ProviderIds,MediaSources,Path&enableUserData=false&enableImages=false", ct).ConfigureAwait(false);
        var rows = response.RootElement.Get("Items");
        if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() != 1 || response.RootElement.Int("TotalRecordCount", 1) != 1)
        {
            throw new ReportingException("Jellyfin could not verify the original item before deletion.", 409);
        }
        var root = rows[0];
        if (root.GuidText("Id") != item.ExternalId || root.Text("Type") != item.Kind.ToString())
        {
            throw new ReportingException("Jellyfin could not verify the original item before deletion.", 409);
        }
        var folder = await VerifyLibraryAsync(c, item, root.Text("Name"), ct).ConfigureAwait(false);
        var items = new List<SourceItem> { ParseItem(c, library, root) };
        if (item.Kind == MediaKind.Series)
        {
            await foreach (var row in _items.ReadAsync(c, item.ExternalId, null, [MediaKind.Episode], ct).ConfigureAwait(false))
            {
                if (row.Text("Type") != "Episode" || row.GuidText("SeriesId") != item.ExternalId)
                {
                    throw new ReportingException("Jellyfin returned an episode outside the verified parent. Resync and review this plan.", 409);
                }
                var episode = ParseItem(c, library, row);
                // A grouped series may span physical locations. Require both the freshly verified
                // series relationship and complete containment in the captured virtual folder.
                if (episode.Files.Count == 0 || episode.Files.Any(file => !IsInLibrary(file.Path, folder.Locations)))
                {
                    throw new ReportingException("Jellyfin could not verify episode library membership. Check the library paths and sync this server.", 409);
                }
                items.Add(episode);
            }
        }
        return new ConnectorSnapshot { Items = items };
    }

    private static bool IsInLibrary(string path, string[]? locations)
    {
        var normalized = path.Replace('\\', '/');
        return !normalized.Split('/').Any(segment => segment is "." or "..") &&
            locations is not null && locations.Any(root => !string.IsNullOrWhiteSpace(root) &&
                normalized.StartsWith(root.Replace('\\', '/').TrimEnd('/') + "/", StringComparison.Ordinal));
    }

    private async Task<JellyfinVirtualFolder> VerifyLibraryAsync(Connection connection, SourceItem captured, string name, CancellationToken ct)
    {
        var folders = await Http.GetAsync<JellyfinVirtualFolder?[]>(connection, "Library/VirtualFolders", ct).ConfigureAwait(false);
        var matches = folders.OfType<JellyfinVirtualFolder>().Where(folder =>
            (Guid.TryParse(folder.ItemId, out var id) ? id.ToString("N") : folder.ItemId) == captured.LibraryId).ToArray();
        if (matches.Length != 1 || connection.LibraryIds.Length > 0 && !connection.LibraryIds.Contains(captured.LibraryId) ||
            !JellyfinMediaTypes.Catalog(matches[0].CollectionType).Contains(captured.Kind) || string.IsNullOrWhiteSpace(name))
        {
            throw new ReportingException("The exact Jellyfin library or item name is missing, ambiguous or no longer allowed. Sync and review this plan.", 409);
        }

        // IDs can bypass folder expansion. Require the exact ID in a separate library-scoped
        // search, and never turn an ignored filter or a search miss into a catalog import.
        using var response = await Http.GetAsync(connection, $"Items?parentId={E(captured.LibraryId)}&recursive=true&startIndex=0&limit=250" +
            $"&includeItemTypes={captured.Kind}&searchTerm={E(name)}&excludeItemTypes=BoxSet&collapseBoxSetItems=false" +
            "&enableImages=false&enableUserData=false&enableTotalRecordCount=true", ct).ConfigureAwait(false);
        var rows = response.RootElement.Get("Items");
        if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() > 250 ||
            response.RootElement.Int("TotalRecordCount", rows.GetArrayLength()) != rows.GetArrayLength())
        {
            throw new ReportingException("Jellyfin returned incomplete or excessive library search results. Sync and review the selected item.", 409);
        }
        var exact = rows.EnumerateArray().Where(row => row.GuidText("Id") == captured.ExternalId).ToArray();
        if (exact.Length != 1)
        {
            throw new ReportingException("Fresh Jellyfin library membership could not be proven for the selected item. Sync and review the original library.", 409);
        }
        if (exact[0].Text("Type") != captured.Kind.ToString())
        {
            throw new ReportingException("Fresh Jellyfin library membership returned a changed item type. Sync and review the original item.", 409);
        }
        return matches[0];
    }

    /// <inheritdoc />
    public override async Task<ConnectorSnapshot> ReadUsageForDeletionAsync(Connection c, SourceItem item, IReadOnlyList<SourceItem> inventory, CancellationToken ct)
    {
        using var users = await Http.GetAsync(c, "Users", ct).ConfigureAwait(false);
        if (users.RootElement.ValueKind != JsonValueKind.Array || users.RootElement.GetArrayLength() == 0)
        {
            throw new ReportingException("Jellyfin did not return the users required to check playback.", 409);
        }
        var ids = users.RootElement.EnumerateArray().Select(user => user.GuidText("Id")).ToArray();
        if (ids.Any(string.IsNullOrWhiteSpace) || ids.Distinct(StringComparer.Ordinal).Count() != ids.Length)
        {
            throw new ReportingException("Jellyfin returned missing or duplicate users while checking playback.", 409);
        }
        var playable = inventory.Where(source => source.Kind != MediaKind.Series)
            .Select(source => source.ExternalId).ToHashSet(StringComparer.Ordinal);
        var results = new List<UsageCounter>[ids.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0, ids.Length),
            new ParallelOptions { MaxDegreeOfParallelism = ImportConcurrency, CancellationToken = ct }, async (index, token) =>
            {
                var userId = ids[index];
                var counters = new List<UsageCounter>();
                if (item.Kind == MediaKind.Series)
                {
                    await foreach (var row in _items.ReadAsync(c, item.ExternalId, userId, [MediaKind.Episode], token).ConfigureAwait(false))
                    {
                        if (row.Text("Type") != "Episode")
                        {
                            throw new ReportingException("Jellyfin returned incomplete episode usage data.", 409);
                        }
                        counters.Add(VerifiedCounter(c, userId, row));
                    }
                }
                else
                {
                    // The user-library route can return 404 when one account cannot browse this
                    // library. Use the administrator's exact inventory key with that user's data.
                    // Membership was proven separately and must never be inferred from this read.
                    using var doc = await Http.GetAsync(c, $"Items?ids={E(item.ExternalId)}&userId={E(userId)}" +
                        "&enableUserData=true&enableImages=false&enableTotalRecordCount=true", token).ConfigureAwait(false);
                    var rows = doc.RootElement.Get("Items");
                    if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() != 1 || doc.RootElement.Int("TotalRecordCount", 1) != 1)
                    {
                        throw new ReportingException("Jellyfin did not return one playback record for the original item.", 409);
                    }
                    var row = rows[0];
                    if (row.GuidText("Id") != item.ExternalId || row.Text("Type") != item.Kind.ToString())
                    {
                        throw new ReportingException("Jellyfin could not verify playback for the original item.", 409);
                    }
                    counters.Add(VerifiedCounter(c, userId, row));
                }
                if (counters.Count != playable.Count || !playable.SetEquals(counters.Select(counter => counter.ExternalItemId)))
                {
                    throw new ReportingException("Jellyfin did not return playback for the entire verified inventory. Sync and review this title.", 409);
                }
                results[index] = counters;
            }).ConfigureAwait(false);
        return new ConnectorSnapshot { Counters = [.. results.SelectMany(rows => rows)] };
    }

    private static UsageCounter VerifiedCounter(Connection connection, string userId, JsonElement row)
    {
        var data = row.Get("UserData");
        if (data.ValueKind != JsonValueKind.Object || data.Int("PlayCount", -1) < 0 ||
            data.GuidText("ItemId") is { Length: > 0 } key && key != row.GuidText("Id") ||
            data.Text("LastPlayedDate").Length > 0 && data.Date("LastPlayedDate") is null)
        {
            throw new ReportingException("Jellyfin returned incomplete or mismatched playback data for the selected item.", 409);
        }
        return ParseCounter(connection, userId, row);
    }
}
