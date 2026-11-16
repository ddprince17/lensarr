using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Integrations.Tautulli;

/// <summary>Imports grouped detailed history for a verified associated Plex server.</summary>
/// <param name="http">Bounded provider HTTP transport with configured authentication.</param>
public sealed class TautulliConnector(PlatformHttp http) : PlatformConnector(http)
{
    private const int HistoryVersion = 1;

    /// <inheritdoc />
    public override ProviderKind Kind => ProviderKind.Tautulli;

    /// <inheritdoc />
    public override async Task<ProbeResult> ProbeAsync(Connection c, CancellationToken ct)
    {
        var doc = await Http.GetAsync<TautulliResponse<TautulliServerInfo>>(c, "api/v2?cmd=get_server_info", ct).ConfigureAwait(false);
        if (doc.Response is not { Result: "success", Data: { } data })
        {
            throw new ReportingException("Tautulli could not complete the API command.", 502);
        }
        return new ProbeResult(ProviderJson.RequiredId(data.PmsIdentifier, "pms_identifier"), data.PmsVersion, [], []);
    }

    private static System.Text.Json.JsonElement Data(System.Text.Json.JsonElement root)
    {
        var response = root.Get("response");
        if (response.Text("result") != "success")
        {
            throw new ReportingException("Tautulli could not complete the API command.", 502);
        }
        return response.Get("data");
    }

    /// <inheritdoc />
    public override async Task<ConnectorSnapshot> ReadAsync(Connection c, DateTimeOffset? since, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(c.MediaServerConnectionId))
        {
            throw new ReportingException("Associate Tautulli with its Plex connection before importing.");
        }
        var probe = await ProbeAsync(c, ct).ConfigureAwait(false);
        using var userDoc = await Http.GetAsync(c, "api/v2?cmd=get_users", ct).ConfigureAwait(false);
        var users = Data(userDoc.RootElement).Elements().Select(row =>
        {
            var id = row.RequiredId("user_id");
            return new ExternalUser
            {
                Id = Id(c.Id, id),
                ConnectionId = c.Id,
                ExternalId = id,
                IsSystemIdentity = ProviderSystemIdentity.IsKnown(c.Kind, id),
                IdentityResolved = !ProviderSystemIdentity.IsKnown(c.Kind, id),
                Name = row.Text("friendly_name", row.Text("username")),
                Email = row.Text("email") is { Length: > 0 } email ? email : null,
                Avatar = ArtworkReference.From(row.Text("user_thumb", row.Text("thumb")))
            };
        }).ToList();
        var events = new List<PlayEvent>();
        var seen = new HashSet<string>();
        // Re-read retained history once to capture its identity before using incremental checkpoints.
        var checkpoint = c.PlaybackHistoryVersion >= HistoryVersion ? since : null;
        var after = checkpoint is null ? "" : "&after=" + checkpoint.Value.AddDays(-1).ToString("yyyy-MM-dd");
        for (var start = 0; start < 2_000_000; start += 500)
        {
            using var doc = await Http.GetAsync(c, $"api/v2?cmd=get_history&grouping=1&include_activity=0&start={start}&length=500&order_column=date&order_dir=asc{after}", ct).ConfigureAwait(false);
            var data = Data(doc.RootElement);
            var rows = data.Array("data");
            if (rows.Length == 0)
            {
                break;
            }
            if (!seen.Add(rows[0].RequiredId("row_id")))
            {
                throw new ReportingException("Tautulli repeated a history page.", 502);
            }
            foreach (var row in rows.Where(x => x.Text("media_type") is "movie" or "episode"))
            {
                var eventId = row.Text("reference_id") is { Length: > 0 } reference && reference != "0" ? reference : row.RequiredId("row_id");
                var started = row.Date("started") ?? row.Date("date") ?? throw new ReportingException("Tautulli history has an invalid date.", 502);
                var ended = row.Date("stopped");
                events.Add(new PlayEvent
                {
                    Id = Id(c.Id, "history", eventId),
                    ConnectionId = c.Id,
                    MediaServerConnectionId = c.MediaServerConnectionId,
                    ExternalEventId = eventId,
                    SessionGroupId = eventId,
                    ExternalItemId = row.RequiredId("rating_key"),
                    ContentIdentity = new PlaybackContentIdentity
                    {
                        Kind = row.Text("media_type") == "episode" ? MediaKind.Episode : MediaKind.Movie,
                        Guid = row.Text("guid") is { Length: > 0 } guid ? guid : null,
                        Title = row.Text("title", row.Text("full_title")),
                        Year = row.Number("year") is double year ? (int)year : null,
                        SeriesTitle = row.Text("grandparent_title"),
                        SeasonNumber = row.Number("parent_media_index") is double season ? (int)season : null,
                        EpisodeNumber = row.Number("media_index") is double episode ? (int)episode : null
                    },
                    ExternalUserId = row.RequiredId("user_id"),
                    StartedAt = started,
                    EndedAt = ended,
                    ActiveSeconds = row.Number("play_duration") ?? (ended is null ? null : Math.Max(0, (ended.Value - started).TotalSeconds - (row.Number("paused_counter") ?? 0))),
                    ProgressPercent = row.Number("percent_complete"),
                    Evidence = EvidenceKind.DetailedSession,
                    Title = row.Text("full_title")
                });
            }
            if (rows.Length < 500 || start + rows.Length >= data.Int("recordsFiltered", int.MaxValue))
            {
                break;
            }
        }
        if (events.Count >= 2_000_000)
        {
            throw new ReportingException("Tautulli history exceeded the supported import size.", 502);
        }
        return new ConnectorSnapshot
        {
            Probe = probe,
            Users = users,
            Events = events,
            DetailedHistoryFrom = checkpoint?.AddDays(-1) ?? DateTimeOffset.MinValue,
            PlaybackHistoryVersion = HistoryVersion
        };
    }
}
