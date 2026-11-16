using System.Text.Json;
using System.Text.RegularExpressions;
using DavidHome.Lensarr.Models;
using Microsoft.Extensions.Logging;
using DavidHome.Lensarr.Contracts;

namespace DavidHome.Lensarr.Integrations.Plex;

/// <summary>Imports Plex catalog, native history and live sessions, and verifies API deletion inventories.</summary>
/// <param name="http">Bounded provider HTTP transport with configured authentication.</param>
/// <param name="directory">Authenticated Plex account-directory enrichment.</param>
/// <param name="logger">Reports optional provider failures with their exception details.</param>
/// <param name="diagnostics">Removes provider credentials before logging.</param>
public sealed partial class PlexConnector(PlatformHttp http, PlexUserDirectoryClient directory, ILogger<PlexConnector> logger, IExceptionDiagnostics diagnostics) : PlatformConnector(http)
{
    private readonly ILogger<PlexConnector> _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    private readonly IExceptionDiagnostics _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
    private readonly PlexUserDirectoryClient _directory = directory ?? throw new ArgumentNullException(nameof(directory));
    /// <inheritdoc />
    public override ProviderKind Kind => ProviderKind.Plex;

    /// <inheritdoc />
    public override async Task<ProbeResult> ProbeAsync(Connection c, CancellationToken ct)
    {
        var identity = await Http.GetAsync<PlexResponse<PlexIdentity>>(c, "identity", ct).ConfigureAwait(false);
        var libraries = await Http.GetAsync<PlexResponse<PlexLibraries>>(c, "library/sections", ct).ConfigureAwait(false);
        var container = identity.MediaContainer ?? throw new ReportingException("Unsupported Plex identity response.", 502);
        var sections = libraries.MediaContainer ?? throw new ReportingException("Unsupported Plex library response.", 502);
        var directories = sections.Directory ?? (sections.Size == 0 ? [] :
            throw new ReportingException("Unsupported Plex library response.", 502));
        return new ProbeResult(ProviderJson.RequiredId(container.MachineIdentifier, "machineIdentifier"), container.Version,
            [
                .. directories.Select(x => x ?? throw new ReportingException("Unsupported Plex library entry.", 502))
                    .Where(x => x.Type is "movie" or "show")
                    .Select(x => new LibraryInfo(ProviderJson.RequiredId(x.Key, "key"), x.Title ?? "", x.Type!, x.Uuid))
            ],
            []);
    }

    /// <inheritdoc />
    public override async Task<ConnectorSnapshot> ReadAsync(Connection c, DateTimeOffset? since, CancellationToken ct)
    {
        var probe = await ProbeAsync(c, ct).ConfigureAwait(false);
        var items = new List<SourceItem>();
        foreach (var library in probe.Libraries.Where(x => c.LibraryIds.Length == 0 || c.LibraryIds.Contains(x.Id)))
        {
            foreach (var type in library.Type == "movie" ? new[] { 1 } : new[] { 2, 4 })
            {
                var rows = await PagedAsync(c, $"library/sections/{E(library.Id)}/all?type={type}&includeGuids=1", ct).ConfigureAwait(false);
                items.AddRange(rows.Select(x => ParseItem(c, library, x)));
            }
        }
        var users = new Dictionary<string, ExternalUser>(StringComparer.Ordinal);
        using var accounts = await Http.GetAsync(c, "accounts", ct).ConfigureAwait(false);
        foreach (var row in accounts.RootElement.Get("MediaContainer").Array("Account"))
        {
            var id = row.RequiredId("id");
            var name = row.Text("name").Trim();
            users[id] = new ExternalUser
            {
                Id = Id(c.Id, id),
                ConnectionId = c.Id,
                ExternalId = id,
                Name = name.Length > 0 ? name : "Plex account " + id,
                Avatar = ArtworkReference.From(row.Text("thumb")),
                IdentityResolved = name.Length > 0
            };
        }
        var warnings = probe.Warnings.ToList();
        var path = "status/sessions/history/all?sort=viewedAt:asc";
        if (since is not null)
        {
            path += "&viewedAt%3E=" + since.Value.ToUnixTimeSeconds();
        }
        var events = (await PagedAsync(c, path, ct).ConfigureAwait(false)).Where(x => x.Text("type") is "movie" or "episode").Select(row =>
        {
            var eventId = row.RequiredId("historyKey");
            var user = row.RequiredId("accountID");
            users.TryAdd(user, new ExternalUser
            {
                Id = Id(c.Id, user),
                ConnectionId = c.Id,
                ExternalId = user,
                Name = "Plex account " + user,
                IdentityResolved = false
            });
            return new PlayEvent
            {
                Id = Id(c.Id, "history", eventId),
                ConnectionId = c.Id,
                MediaServerConnectionId = c.Id,
                ExternalEventId = eventId,
                ExternalItemId = row.RequiredId("ratingKey"),
                ExternalUserId = user,
                StartedAt = row.Date("viewedAt") ?? throw new ReportingException("Plex history has an invalid playback date.", 502),
                Evidence = EvidenceKind.NativeHistory,
                RuntimeSeconds = row.Number("duration") / 1000,
                Title = row.Text("title")
            };
        }).ToList();
        var permissions = new List<AccountLibraryAccess>();
        var directoryComplete = await EnrichUsersAsync(c, probe, users, permissions, warnings, ct).ConfigureAwait(false);
        var watchTime = await ReadWatchTimeAsync(c, probe.ServerIdentity, users, warnings, ct).ConfigureAwait(false);
        return new ConnectorSnapshot
        {
            Probe = probe,
            Items = items,
            Users = [.. users.Values],
            LibraryAccess = permissions,
            LibraryAccessComplete = directoryComplete,
            Events = events,
            WatchTime = watchTime,
            CatalogComplete = true,
            Warnings =
            [.. warnings]
        };
    }

    private async Task<ServerWatchTime?> ReadWatchTimeAsync(Connection c, string serverIdentity,
        Dictionary<string, ExternalUser> users, List<string> warnings, CancellationToken ct)
    {
        try
        {
            return await new PlexWatchTimeReader(Http).ReadAsync(c, serverIdentity, users, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ReportingException or HttpRequestException or IOException or JsonException ||
            ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            _logger.LogWarning(_diagnostics.Sanitize(ex, c), "Plex watch-time totals could not be refreshed for connection {ConnectionId}.", c.Id);
            // Optional aggregate duration must not discard a usable catalog and play-history import.
            var remediation = ex switch
            {
                ProviderHttpException { ProviderStatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden } =>
                    "Sign in with the server owner's account and check access to Plex Dashboard statistics.",
                ProviderHttpException { ProviderStatusCode: System.Net.HttpStatusCode.NotFound } =>
                    "Check the server URL, reverse-proxy access to statistics/media and Plex server compatibility.",
                ReportingException => "Check Plex server compatibility and the statistics/media response.",
                _ => "Check server connectivity and retry the import."
            };
            warnings.Add("Plex watch-time totals could not be refreshed. " + remediation +
                " Previous totals retain their original refresh date; optional runtime estimates can be enabled in connection settings.");
            return null;
        }
    }

    private async Task<bool> EnrichUsersAsync(Connection c, ProbeResult probe, Dictionary<string, ExternalUser> users, List<AccountLibraryAccess> permissions, List<string> warnings, CancellationToken ct)
    {
        PlexUserDirectory directory;
        try
        {
            directory = await _directory.ReadAsync(c, probe.ServerIdentity, ct).ConfigureAwait(false);
        }
        catch (ReportingException exception)
        {
            _logger.LogWarning(_diagnostics.Sanitize(exception, c), "Plex account identities could not be refreshed for connection {ConnectionId}.", c.Id);
            // Cloud directory enrichment is optional; a PMS catalog/history import remains useful without it.
            warnings.Add("Plex account names and emails could not be refreshed. Sign in with the server owner's account in Settings and check access to plex.tv. Managed or removed profiles may have no email.");
            return false;
        }
        void Add(string localId, PlexDirectoryUser identity)
        {
            var evidence = identity.LibraryAccess ?? new AccountLibraryAccess { ServerIdentity = probe.ServerIdentity };
            var ids = evidence.LibraryIds.Contains("*") ? probe.Libraries.Select(library => library.Id).ToArray() : evidence.LibraryIds;
            var known = probe.Libraries.Select(library => library.Id).ToHashSet(StringComparer.Ordinal);
            permissions.Add(evidence with
            {
                Id = Id(c.Id, localId),
                ConnectionId = c.Id,
                ExternalId = localId,
                LibraryIds = ids.Where(known.Contains).ToArray(),
                Status = ids.Any(id => !known.Contains(id)) ? LibraryAccessStatus.Unknown : evidence.Status,
                Reason = ids.Any(id => !known.Contains(id)) ? LibraryAccessReason.IncompletePolicy : evidence.Reason,
                Diagnostic = ids.Any(id => !known.Contains(id)) ? new("plexCatalog", LibraryAccessDiagnosticCode.SectionsOutsideCatalog, ["Section.key"]) : evidence.Diagnostic
            });
            users[localId] = new ExternalUser
            {
                Id = Id(c.Id, localId),
                ConnectionId = c.Id,
                ExternalId = localId,
                Name = identity.Name,
                Email = identity.Email,
                Avatar = ArtworkReference.From(identity.Thumb),
                IdentityResolved = true,
                ProviderAccountId = identity.Id,
                IsManaged = identity.IsManaged
            };
        }
        // PMS history uses one for the owner; every other association requires the exact cloud identifier.
        Add("1", directory.Owner);
        foreach (var identity in directory.Users.Values.Where(identity => identity.Id != directory.Owner.Id &&
            (users.ContainsKey(identity.Id) || directory.ServerUserIds.Contains(identity.Id))))
        {
            Add(identity.Id, identity);
        }
        var observed = permissions.Select(access => access.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var user in users.Values.Where(user => !observed.Contains(user.Id)))
        {
            var stillShared = directory.ServerUserIds.Contains(user.ExternalId);
            permissions.Add(new AccountLibraryAccess
            {
                Id = user.Id,
                ConnectionId = c.Id,
                ExternalId = user.ExternalId,
                ServerIdentity = probe.ServerIdentity,
                Status = stillShared ? LibraryAccessStatus.Unknown : LibraryAccessStatus.Denied,
                Reason = stillShared ? LibraryAccessReason.IncompletePolicy : LibraryAccessReason.NoLibraries,
                Diagnostic = stillShared ? new("plexDirectory", LibraryAccessDiagnosticCode.MissingDirectoryAccount, ["User.id"]) : null
            });
        }
        return true;
    }

    private async Task<JsonElement[]> PagedAsync(Connection c, string path, CancellationToken ct, SourceItem? membership = null)
    {
        var rows = new List<JsonElement>();
        var seen = new HashSet<string>();
        for (var start = 0; start < 2_000_000; start += 200)
        {
            using var page = await Http.GetAsync(c, path, ct, start, 200).ConfigureAwait(false);
            var container = page.RootElement.Get("MediaContainer");
            var batch = container.Array("Metadata");
            if (membership is not null)
            {
                VerifyLibrary(c, membership, container, batch);
            }
            if (batch.Length == 0)
            {
                return [.. rows];
            }
            var pageIdentity = batch[0].Text("historyKey", batch[0].Text("ratingKey"));
            if (!seen.Add(pageIdentity))
            {
                throw new ReportingException("Plex repeated a page; the import was stopped without replacing the catalog.", 502);
            }
            rows.AddRange(batch.Select(x => x.Clone()));
            if (batch.Length < 200 || (container.Int("totalSize") > 0 && rows.Count >= container.Int("totalSize")))
            {
                return [.. rows];
            }
        }
        throw new ReportingException("Plex pagination exceeded the supported import size.", 502);
    }

    /// <summary>Normalizes one provider catalog row while preserving source dates and unknown file sizes.</summary>
    /// <param name="c">The configured source connection with its upstream identity and credentials.</param>
    /// <param name="library">The provider-scoped library containing this catalog item.</param>
    /// <param name="row">A provider catalog JSON row, retaining metadata provenance and unknown sizes.</param>
    /// <returns>Normalizes one provider catalog row while preserving source dates and unknown file sizes.</returns>
    public static SourceItem ParseItem(Connection c, LibraryInfo library, JsonElement row)
    {
        var externalId = row.RequiredId("ratingKey");
        var ids = new Dictionary<string, string>();
        foreach (var guid in row.Array("Guid").Select(x => x.Text("id")).Append(row.Text("guid")))
        {
            var match = ProviderIdRegex().Match(guid);
            if (match.Success)
            {
                var type = match.Groups[1].Value.ToLowerInvariant().Replace("themoviedb", "tmdb").Replace("thetvdb", "tvdb");
                ids[type] = match.Groups[2].Value;
            }
        }
        return new SourceItem
        {
            Id = Id(c.Id, externalId),
            ConnectionId = c.Id,
            ExternalId = externalId,
            LibraryId = library.Id,
            LibraryUuid = library.Uuid,
            LibraryName = library.Name,
            Title = row.Text("title"),
            Kind = row.Text("type") switch { "show" => MediaKind.Series, "episode" => MediaKind.Episode, _ => MediaKind.Movie },
            Year = row.Number("year") is double year ? (int)year : null,
            SeriesExternalId = row.Text("grandparentRatingKey") is { Length: > 0 } parent ? parent : null,
            SeriesTitle = row.Text("grandparentTitle"),
            SeasonNumber = row.Number("parentIndex") is double season ? (int)season : null,
            EpisodeNumber = row.Number("index") is double episode ? (int)episode : null,
            EpisodeEndNumber = row.Number("indexEnd") is double end ? (int)end : null,
            ItemDeletionVerified = row.Array("Media").Any() && row.Array("Media").All(media => media.Text("id").Length > 0 &&
                media.Array("Part").Any() && media.Array("Part").All(part => part.Text("id").Length > 0 && part.Text("file").Length > 0)),
            Genres = row.Strings("Genre"),
            Tags = row.Strings("Label"),
            Collections = row.Strings("Collection"),
            ContentRating = row.Text("contentRating"),
            ProviderIds = ids,
            ContentGuid = row.Text("guid") is { Length: > 0 } contentGuid ? contentGuid : null,
            SourceAddedAt = row.Date("addedAt"),
            RuntimeSeconds = row.Number("duration") / 1000,
            Poster = PosterReference(row.Text("thumb")),
            SeasonExternalId = row.Text("type") == "episode" && row.Text("parentRatingKey") is { Length: > 0 } seasonId ? seasonId : null,
            SeasonPoster = row.Text("type") == "episode" ? PosterReference(row.Text("parentThumb")) : null,
            Files =
            [
                .. row.Array("Media").SelectMany(media => media.Array("Part").Where(part => part.Text("file").Length > 0)
                    .Select(part => new MediaFile(part.Text("file"), part.Number("size") is double size ? (long)size : null,
                        row.Text("editionTitle"), media.Text("id"), part.Text("id"))))
            ]
        };
    }

    private static ArtworkReference? PosterReference(string url)
    {
        var version = url.Split('?', 2)[0].Split('/').LastOrDefault();
        return ArtworkReference.From(url, version is { Length: >= 6 } && version.All(char.IsAsciiDigit) ? version : null);
    }

    /// <inheritdoc />
    public override async Task<PlaybackObservation[]> ObserveAsync(Connection c, CancellationToken ct)
    {
        using var doc = await Http.GetAsync(c, "status/sessions", ct).ConfigureAwait(false);
        return
        [
            .. doc.RootElement.Get("MediaContainer").Array("Metadata").Where(x => x.Text("type") is "movie" or "episode")
                .Select(x => new PlaybackObservation(x.Get("Session").Text("id", x.Text("sessionKey")),
                    x.RequiredId("ratingKey"), x.Get("User").RequiredId("id"), x.Number("viewOffset") / 1000 ?? 0,
                    x.Get("Player").Text("state") != "playing",
                    x.Number("duration") > 0 ? 100 * x.Number("viewOffset") / x.Number("duration") : null))
        ];
    }

    /// <inheritdoc />
    public override async Task<ActivePlayback[]> ActiveAsync(Connection c, CancellationToken ct) =>
        [.. (await ObserveAsync(c, ct).ConfigureAwait(false)).Select(x => new ActivePlayback(c.Id, x.ExternalItemId, x.ExternalUserId))];

    /// <inheritdoc />
    public override Task DeleteAsync(Connection c, SourceItem item, CancellationToken ct) =>
        Http.SendAsync(c, HttpMethod.Delete, "library/metadata/" + E(item.ExternalId), null, ct);

    /// <inheritdoc />
    public override async Task<SourceItem[]> ReadForDeletionAsync(Connection c, SourceItem item, CancellationToken ct)
    {
        var library = new LibraryInfo(item.LibraryId, item.LibraryName, item.Kind == MediaKind.Series ? "show" : "movie", item.LibraryUuid);
        var root = await PagedAsync(c, "library/metadata/" + E(item.ExternalId) + "?includeGuids=1", ct, item).ConfigureAwait(false);
        var leaves = item.Kind == MediaKind.Series
            ? await PagedAsync(c, "library/metadata/" + E(item.ExternalId) + "/allLeaves?includeGuids=1", ct, item).ConfigureAwait(false) : [];
        if (root.Length != 1 || root[0].Text("ratingKey") != item.ExternalId ||
            root[0].Text("type") != (item.Kind == MediaKind.Series ? "show" : item.Kind == MediaKind.Episode ? "episode" : "movie") ||
            leaves.Any(leaf => leaf.Text("type") != "episode" || leaf.Text("grandparentRatingKey") != item.ExternalId))
        {
            throw new ReportingException("Plex could not verify the original item before deletion.", 409);
        }
        return [.. root.Concat(leaves).Select(x => ParseItem(c, library, x))];
    }

    private static void VerifyLibrary(Connection connection, SourceItem item, JsonElement container, JsonElement[] rows)
    {
        if (!long.TryParse(item.LibraryId, out var expected) || expected <= 0 ||
            connection.LibraryIds.Length > 0 && !connection.LibraryIds.Contains(item.LibraryId))
        {
            throw new ReportingException("The captured Plex library is no longer an allowed verified section. Resync and review this plan.", 409);
        }
        var containerId = container.Text("librarySectionID");
        var uuid = container.Text("librarySectionUUID");
        if (!string.IsNullOrWhiteSpace(item.LibraryUuid) && uuid != item.LibraryUuid)
        {
            throw new ReportingException("The Plex section UUID changed or could not be verified. Resync and create a new reviewed plan.", 409);
        }
        foreach (var row in rows.DefaultIfEmpty())
        {
            var rowId = row.ValueKind == JsonValueKind.Undefined ? "" : row.Text("librarySectionID");
            var actual = rowId.Length > 0 ? rowId : containerId;
            if (!long.TryParse(actual, out var value) || value != expected ||
                containerId.Length > 0 && (!long.TryParse(containerId, out var parent) || parent != expected))
            {
                throw new ReportingException("Fresh Plex metadata did not prove this item's exact library membership. Resync and review the selected scope.", 409);
            }
        }
    }

    /// <inheritdoc />
    public override async Task<ConnectorSnapshot> ReadUsageForDeletionAsync(Connection c, SourceItem item, CancellationToken ct)
    {
        var since = DateTimeOffset.UtcNow.AddHours(-2).ToUnixTimeSeconds();
        var rows = await PagedAsync(c, "status/sessions/history/all?sort=viewedAt:asc&viewedAt%3E=" + since, ct).ConfigureAwait(false);
        return new ConnectorSnapshot
        {
            Events =
            [
                .. rows.Where(x => x.Text("type") is "movie" or "episode").Select(x => new PlayEvent
                {
                    Id = Id(c.Id, "history", x.RequiredId("historyKey")),
                    ConnectionId = c.Id,
                    MediaServerConnectionId = c.Id,
                    ExternalEventId = x.RequiredId("historyKey"),
                    ExternalItemId = x.RequiredId("ratingKey"),
                    ExternalUserId = x.RequiredId("accountID"),
                    Evidence = EvidenceKind.NativeHistory,
                    StartedAt = x.Date("viewedAt") ?? throw new ReportingException("Plex supplied an invalid playback date.", 502)
                })
            ]
        };
    }

    [GeneratedRegex(@"(tmdb|imdb|tvdb|themoviedb|thetvdb)://([^/?]+)", RegexOptions.IgnoreCase)]
    private static partial Regex ProviderIdRegex();
}
