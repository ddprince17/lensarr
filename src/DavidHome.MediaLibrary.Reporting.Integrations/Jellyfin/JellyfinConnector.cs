using System.Net;
using System.Text.Json;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Integrations.Jellyfin;

/// <summary>Imports Jellyfin catalog, user counters, live sessions and optional Playback Reporting history.</summary>
/// <param name="http">Bounded provider HTTP transport with configured authentication.</param>
public sealed class JellyfinConnector(PlatformHttp http) : PlatformConnector(http)
{
    /// <inheritdoc />
    public override ProviderKind Kind => ProviderKind.Jellyfin;

    /// <inheritdoc />
    public override async Task<ProbeResult> ProbeAsync(Connection c, CancellationToken ct)
    {
        var info = await Http.GetAsync<JellyfinSystemInfo>(c, "System/Info", ct).ConfigureAwait(false);
        var libraries = await Http.GetAsync<JellyfinVirtualFolder?[]>(c, "Library/VirtualFolders", ct).ConfigureAwait(false);
        return new ProbeResult(ProviderJson.RequiredId(info.Id, "Id"), info.Version,
            libraries.Select(x => x ?? throw new ReportingException("Unsupported Jellyfin library entry.", 502))
                .Where(x => x.CollectionType is "movies" or "tvshows" or "" or null)
                .Select(x => new LibraryInfo(Guid.TryParse(x.ItemId, out var id) ? id.ToString("N") :
                    ProviderJson.RequiredId(x.ItemId, "ItemId"), x.Name ?? "", x.CollectionType ?? "")).ToArray(),
            ["Jellyfin counters can be edited and do not establish historical viewing hours."]);
    }

    /// <inheritdoc />
    public override async Task<ConnectorSnapshot> ReadAsync(Connection c, DateTimeOffset? since, CancellationToken ct)
    {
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
        var counters = new List<UsageCounter>();
        foreach (var library in libraries)
        {
            items.AddRange((await PagedItemsAsync(c, library.Id, null, ct).ConfigureAwait(false)).Select(x => ParseItem(c, library, x)));
            foreach (var user in users)
            {
                foreach (var row in await PagedItemsAsync(c, library.Id, user.ExternalId, ct).ConfigureAwait(false))
                {
                    if (row.Text("Type") is not ("Movie" or "Episode"))
                    {
                        continue;
                    }
                    var data = row.Get("UserData");
                    var externalId = row.GuidText("Id");
                    counters.Add(new UsageCounter
                    {
                        Id = Id(c.Id, "counter", externalId, user.ExternalId),
                        ConnectionId = c.Id,
                        ExternalItemId = externalId,
                        ExternalUserId = user.ExternalId,
                        PlayCount = data.Int("PlayCount"),
                        LastPlayedAt = data.Date("LastPlayedDate"),
                        HasResumePosition = data.Number("PlaybackPositionTicks") > 0,
                        ObservedAt = DateTimeOffset.UtcNow
                    });
                }
            }
        }
        var events = new List<PlayEvent>();
        var warnings = new List<string>(probe.Warnings);
        DateTimeOffset? detailedFrom = null;
        if (c.ImportPlaybackReporting)
        {
            var start = since ?? DateTimeOffset.UtcNow.AddDays(-c.HistoryImportDays);
            var days = Math.Clamp((int)(DateTimeOffset.UtcNow - start).TotalDays + 2, 1, c.HistoryImportDays + 2);
            using var activity = await ReadPlaybackActivityAsync(c, days, ct).ConfigureAwait(false);
            if (activity is null)
            {
                warnings.Add("Playback Reporting is not installed. Imported counters and future session observations remain available.");
            }
            else
            {
                if (activity.RootElement.ValueKind != JsonValueKind.Array)
                {
                    throw new ReportingException("Unsupported Playback Reporting activity response.", 502);
                }
                detailedFrom = DateTimeOffset.UtcNow.AddDays(-days);
                foreach (var user in activity.RootElement.Elements().Where(x => x.Text("user_id") != "labels_user"))
                {
                    var userId = user.GuidText("user_id");
                    var usage = user.Get("user_usage");
                    if (usage.ValueKind != JsonValueKind.Object)
                    {
                        throw new ReportingException("Unsupported Jellyfin Playback Reporting response.", 502);
                    }
                    foreach (var date in usage.EnumerateObject().Where(x => x.Value.TryGetInt64(out var count) && count > 0))
                    {
                        using var records = await Http.GetAsync(c, $"user_usage_stats/{E(userId)}/{E(date.Name)}/GetItems?filter=movies,series&timezoneOffset=0", ct).ConfigureAwait(false);
                        foreach (var row in records.RootElement.Elements())
                        {
                            var eventId = row.RequiredId("RowId");
                            var rawTime = row.Text("Time");
                            var playedAt = (rawTime.Contains('T') || rawTime.Contains(' ') ? row.Date("Time") :
                                JsonSerializer.SerializeToElement(new { date = date.Name + "T" + rawTime }, ModelJson.Options).Date("date"))
                                ?? throw new ReportingException("Playback Reporting supplied an invalid playback timestamp.", 502);
                            events.Add(new PlayEvent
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
                            });
                        }
                    }
                }
            }
        }
        return new ConnectorSnapshot
        {
            Probe = probe,
            Items = items,
            Users = users,
            Counters = counters,
            Events = events,
            CatalogComplete = true,
            DetailedHistoryFrom = detailedFrom,
            Warnings = warnings.ToArray()
        };
    }

    private async Task<JsonDocument?> ReadPlaybackActivityAsync(Connection c, int days, CancellationToken ct)
    {
        try
        {
            return await Http.GetAsync(c,
                $"user_usage_stats/PlayActivity?days={days}&dataType=count&filter=movies,series&timezoneOffset=0", ct).ConfigureAwait(false);
        }
        catch (PlatformResponseException ex) when (ex.ProviderStatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    private async Task<JsonElement[]> PagedItemsAsync(Connection c, string parentId, string? userId, CancellationToken ct)
    {
        var result = new List<JsonElement>();
        var seen = new HashSet<string>();
        for (var offset = 0; offset < 2_000_000; offset += 250)
        {
            var path = $"Items?parentId={E(parentId)}&recursive=true&includeItemTypes=Movie,Series,Episode&startIndex={offset}&limit=250" +
                "&fields=DateCreated,Genres,Tags,ProviderIds,MediaSources,Path&enableUserData=" + (userId is null ? "false" : "true&userId=" + E(userId));
            using var page = await Http.GetAsync(c, path, ct).ConfigureAwait(false);
            if (page.RootElement.Get("Items").ValueKind != JsonValueKind.Array)
            {
                throw new ReportingException("Unsupported Jellyfin item page; the previous catalog is preserved.", 502);
            }
            var rows = page.RootElement.Array("Items");
            if (rows.Length == 0)
            {
                return result.ToArray();
            }
            if (!seen.Add(rows[0].RequiredId("Id")))
            {
                throw new ReportingException("Jellyfin repeated an item page.", 502);
            }
            result.AddRange(rows.Select(x => x.Clone()));
            if (rows.Length < 250 || result.Count >= page.RootElement.Int("TotalRecordCount", int.MaxValue))
            {
                return result.ToArray();
            }
        }
        throw new ReportingException("Jellyfin pagination exceeded the supported import size.", 502);
    }

    /// <summary>Normalizes one provider catalog row while preserving source dates and unknown file sizes.</summary>
    /// <param name="c">The configured source connection with its upstream identity and credentials.</param>
    /// <param name="library">The provider-scoped library containing this catalog item.</param>
    /// <param name="row">A provider catalog JSON row, retaining metadata provenance and unknown sizes.</param>
    /// <returns>Normalizes one provider catalog row while preserving source dates and unknown file sizes.</returns>
    public static SourceItem ParseItem(Connection c, LibraryInfo library, JsonElement row)
    {
        var id = row.GuidText("Id");
        var providerIds = row.Get("ProviderIds");
        var files = row.Array("MediaSources").Where(x => x.Text("Path").Length > 0)
            .Select(x => new MediaFile(x.Text("Path"), x.Number("Size") is double size ? (long)size : null, x.Text("Name"))).ToList();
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
            SeasonNumber = row.Number("ParentIndexNumber") is double season ? (int)season : null,
            EpisodeNumber = row.Number("IndexNumber") is double episode ? (int)episode : null,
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
        return sessions.RootElement.Elements().Where(x => x.Get("NowPlayingItem").Text("Type") is "Movie" or "Episode")
            .Select(x => new PlaybackObservation(x.RequiredId("Id"), x.Get("NowPlayingItem").GuidText("Id"), x.GuidText("UserId"),
                x.Get("PlayState").Number("PositionTicks") / 10_000_000 ?? 0, x.Get("PlayState").Bool("IsPaused"),
                x.Get("NowPlayingItem").Number("RunTimeTicks") > 0 ? 100 * x.Get("PlayState").Number("PositionTicks") / x.Get("NowPlayingItem").Number("RunTimeTicks") : null)).ToArray();
    }

    /// <inheritdoc />
    public override async Task<ActivePlayback[]> ActiveAsync(Connection c, CancellationToken ct) =>
        (await ObserveAsync(c, ct).ConfigureAwait(false)).Select(x => new ActivePlayback(c.Id, x.ExternalItemId, x.ExternalUserId)).ToArray();

    /// <inheritdoc />
    public override Task DeleteAsync(Connection c, SourceItem item, CancellationToken ct) =>
        Http.SendAsync(c, HttpMethod.Delete, "Items/" + E(item.ExternalId), null, ct);

    /// <inheritdoc />
    public override async Task<SourceItem[]> ReadForDeletionAsync(Connection c, SourceItem item, CancellationToken ct)
    {
        var library = new LibraryInfo(item.LibraryId, item.LibraryName, item.Kind == MediaKind.Series ? "tvshows" : "movies");
        using var root = await Http.GetAsync(c, "Items/" + E(item.ExternalId) + "?fields=DateCreated,Genres,Tags,ProviderIds,MediaSources,Path", ct).ConfigureAwait(false);
        if (root.RootElement.GuidText("Id") != item.ExternalId)
        {
            throw new ReportingException("Jellyfin could not verify the original item before deletion.", 409);
        }
        var leaves = item.Kind == MediaKind.Series ? await PagedItemsAsync(c, item.ExternalId, null, ct).ConfigureAwait(false) : [];
        return new[] { ParseItem(c, library, root.RootElement) }.Concat(leaves.Where(x => x.Text("Type") == "Episode")
            .Select(x => ParseItem(c, library, x))).ToArray();
    }

    /// <inheritdoc />
    public override async Task<ConnectorSnapshot> ReadUsageForDeletionAsync(Connection c, SourceItem item, CancellationToken ct)
    {
        using var users = await Http.GetAsync(c, "Users", ct).ConfigureAwait(false);
        var counters = new List<UsageCounter>();
        foreach (var user in users.RootElement.Elements())
        {
            var userId = user.GuidText("Id");
            System.Text.Json.JsonElement[] rows;
            if (item.Kind == MediaKind.Series)
            {
                rows = await PagedItemsAsync(c, item.ExternalId, userId, ct).ConfigureAwait(false);
            }
            else
            {
                using var doc = await Http.GetAsync(c, "Items/" + E(item.ExternalId) + "?userId=" + E(userId) + "&enableUserData=true", ct).ConfigureAwait(false);
                rows = [doc.RootElement.Clone()];
            }
            foreach (var row in rows.Where(x => x.Text("Type") is "Movie" or "Episode"))
            {
                var externalId = row.GuidText("Id");
                var data = row.Get("UserData");
                counters.Add(new UsageCounter
                {
                    Id = Id(c.Id, "counter", externalId, userId),
                    ConnectionId = c.Id,
                    ExternalItemId = externalId,
                    ExternalUserId = userId,
                    PlayCount = data.Int("PlayCount"),
                    LastPlayedAt = data.Date("LastPlayedDate"),
                    HasResumePosition = data.Number("PlaybackPositionTicks") > 0,
                    ObservedAt = DateTimeOffset.UtcNow
                });
            }
        }
        return new ConnectorSnapshot { Counters = counters };
    }
}
