using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Integrations.Seerr;

/// <summary>Imports requests and verified Jellyfin account associations; requests never become plays.</summary>
/// <param name="http">Bounded provider HTTP transport with configured authentication.</param>
public sealed class SeerrConnector(PlatformHttp http) : PlatformConnector(http)
{
    /// <inheritdoc />
    public override ProviderKind Kind => ProviderKind.Seerr;

    /// <inheritdoc />
    public override async Task<ProbeResult> ProbeAsync(Connection c, CancellationToken ct)
    {
        var status = await Http.GetAsync<PlatformVersionResponse>(c, "api/v1/status", ct).ConfigureAwait(false);
        return new ProbeResult("seerr:" + c.BaseUrl.TrimEnd('/'), status.Version, [], []);
    }

    /// <inheritdoc />
    public override async Task<ConnectorSnapshot> ReadAsync(Connection c, DateTimeOffset? since, CancellationToken ct)
    {
        var requests = new List<MediaRequest>();
        var users = new Dictionary<string, ExternalUser>();
        var seen = new HashSet<string>();
        var observedAt = DateTimeOffset.UtcNow;
        for (var skip = 0; skip < 2_000_000; skip += 100)
        {
            using var page = await Http.GetAsync(c, $"api/v1/request?take=100&skip={skip}&filter=all&sort=added&sortDirection=asc", ct).ConfigureAwait(false);
            var rows = page.RootElement.Array("results");
            if (rows.Length == 0)
            {
                break;
            }
            if (!seen.Add(rows[0].RequiredId("id")))
            {
                throw new ReportingException("Seerr repeated a request page.", 502);
            }
            foreach (var row in rows)
            {
                var requester = row.Get("requestedBy");
                var userId = requester.Text("id");
                var requesterName = new[] { requester.Text("displayName"), requester.Text("username"), requester.Text("plexUsername") }
                    .FirstOrDefault(name => !string.IsNullOrWhiteSpace(name))?.Trim();
                if (!string.IsNullOrWhiteSpace(userId) && requesterName is not null)
                {
                    users[userId] = new ExternalUser
                    {
                        Id = Id(c.Id, userId),
                        ConnectionId = c.Id,
                        ExternalId = userId,
                        Name = requesterName,
                        Email = requester.Text("email"),
                        Avatar = ArtworkReference.From(requester.Text("avatar"), requester.Text("avatarVersion", requester.Text("avatarETag"))),
                        // Plex cloud user IDs and PMS account IDs are different namespaces
                        // (particularly for the owner). Never link them by numeric coincidence.
                        MediaServerUserId = requester.Text("jellyfinUserId") is { Length: > 0 } jellyfinId ? NormalizeGuid(jellyfinId) : null,
                        JoinedAt = requester.Date("createdAt")
                    };
                }
                var media = row.Get("media");
                requests.Add(new MediaRequest
                {
                    Id = Id(c.Id, row.RequiredId("id")),
                    ConnectionId = c.Id,
                    ExternalId = row.RequiredId("id"),
                    ExternalUserId = userId,
                    RequesterName = requesterName,
                    Kind = row.Text("type", media.Text("mediaType")) == "tv" ? MediaKind.Series : MediaKind.Movie,
                    TmdbId = media.Text("tmdbId"),
                    TvdbId = media.Text("tvdbId"),
                    Status = row.Text("status"),
                    RequestedAt = row.Date("createdAt"),
                    LastObservedAt = observedAt,
                    Is4K = row.Bool("is4k"),
                    Seasons = [.. row.Array("seasons").Select(x => x.ValueKind == System.Text.Json.JsonValueKind.Number && x.TryGetInt32(out var number)
                        ? number : x.Int("seasonNumber", -1)).Where(number => number >= 0).Distinct().Order()]
                });
            }
            if (rows.Length < 100 || skip + rows.Length >= page.RootElement.Get("pageInfo").Int("results", int.MaxValue))
            {
                break;
            }
        }
        return new ConnectorSnapshot { Probe = await ProbeAsync(c, ct).ConfigureAwait(false), Requests = requests, Users = [.. users.Values] };
    }

    private static string NormalizeGuid(string raw) => Guid.TryParse(raw, out var id) ? id.ToString("N") : raw;
}
