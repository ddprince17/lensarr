using System.Security.Cryptography;
using System.Text.Json;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Integrations.Servarr;

internal sealed class ServarrEpisodeMonitoring(PlatformHttp http)
{
    internal async Task<EpisodeMonitoringPlan> ReviewAsync(Connection connection, SourceItem series, SourceItem[] selected, CancellationToken ct)
    {
        if (connection.Kind != ProviderKind.Sonarr || series.Kind != MediaKind.Series || selected.Length is < 1 or > 200 ||
            !series.ProviderIds.TryGetValue("tvdb", out var tvdb) || selected.Any(episode => episode.Kind != MediaKind.Episode ||
                episode.ConnectionId != series.ConnectionId || episode.SeriesExternalId != series.ExternalId ||
                episode.SeasonNumber is not >= 0 || episode.EpisodeNumber is not > 0))
        {
            throw new ReportingException("Selective monitoring requires an exact parent TVDB identity and verified episode membership.", 409);
        }
        using var catalog = await http.GetAsync(connection, "api/v3/series", ct).ConfigureAwait(false);
        var matches = catalog.RootElement.Elements().Where(row => row.Text("tvdbId") == tvdb).ToArray();
        if (matches.Length != 1 || !int.TryParse(matches[0].Text("id"), out var seriesId) || seriesId <= 0)
        {
            throw new ReportingException("Sonarr did not identify exactly one matching parent series.", 409);
        }
        using var document = await http.GetAsync(connection, "api/v3/episode?seriesId=" + seriesId, ct).ConfigureAwait(false);
        var episodes = document.RootElement.Elements().ToArray();
        using var inventory = await http.GetAsync(connection, "api/v3/episodefile?seriesId=" + seriesId, ct).ConfigureAwait(false);
        var files = inventory.RootElement.Elements().ToArray();
        var selectedRows = new List<JsonElement>();
        foreach (var source in selected)
        {
            var rows = episodes.Where(row => row.Number("seasonNumber") == source.SeasonNumber && row.Number("episodeNumber") == source.EpisodeNumber &&
                row.Number("seriesId") == seriesId).ToArray();
            if (rows.Length != 1 || rows[0].Number("id") is not > 0 || rows[0].Number("episodeFileId") is not > 0 ||
                source.ProviderIds.TryGetValue("tvdb", out var episodeTvdb) && rows[0].Text("tvdbId") != episodeTvdb)
            {
                throw new ReportingException("Sonarr episode identity or file membership is missing or ambiguous.", 409);
            }
            var file = files.Where(file => file.Number("id") == rows[0].Number("episodeFileId")).ToArray();
            if (file.Length != 1 || source.Files.Count != 1 || Normalize(file[0].Text("path")) is not { } path ||
                Normalize(source.Files[0].Path) != path || file[0].Number("size") is not > 0 ||
                source.Files[0].SizeBytes != (long?)file[0].Number("size"))
            {
                throw new ReportingException("The associated Sonarr file path/size does not exactly match this media-server episode. Review the mapping.", 409);
            }
            selectedRows.Add(rows[0]);
        }
        var ids = selectedRows.Select(row => checked((int)row.Number("id")!.Value)).Distinct().Order().ToArray();
        var addressed = ids.Select(id => (double)id).ToHashSet();
        if (ids.Length != selectedRows.Count || episodes.Count(row => addressed.Contains(row.Number("id") ?? 0)) != ids.Length)
        {
            throw new ReportingException("Sonarr returned reused or duplicate episode addresses. Resync and review the exact mapping.", 409);
        }
        var fileIds = selectedRows.Select(row => row.Number("episodeFileId")).Distinct().ToArray();
        if (episodes.Any(row => fileIds.Contains(row.Number("episodeFileId")) && !ids.Contains(checked((int)(row.Number("id") ?? 0)))))
        {
            throw new ReportingException("A Sonarr file is attached to an unselected episode. Review a complete affected scope.", 409);
        }
        return new EpisodeMonitoringPlan
        {
            SeriesTvdbId = tvdb,
            SeriesId = seriesId,
            EpisodeIds = ids,
            SourceItemIds = selected.Select(source => source.Id).Order().ToArray(),
            Fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
            {
                seriesId,
                tvdb,
                ids,
                Members = selectedRows.OrderBy(row => row.Number("id")).Select(row => new
                {
                    Id = row.Text("id"),
                    File = row.Text("episodeFileId"),
                    Tvdb = row.Text("tvdbId"),
                    Season = row.Number("seasonNumber"),
                    Episode = row.Number("episodeNumber")
                }),
                Files = files.Where(row => fileIds.Contains(row.Number("id"))).OrderBy(row => row.Number("id"))
                    .Select(row => new { Id = row.Text("id"), Path = row.Text("path"), Size = row.Number("size") })
            }, ModelJson.Options)))
        };
    }

    internal async Task ApplyAsync(Connection connection, SourceItem series, SourceItem[] episodes, EpisodeMonitoringPlan plan, CancellationToken ct)
    {
        var current = await ReviewAsync(connection, series, episodes, ct).ConfigureAwait(false);
        if (current.Fingerprint != plan.Fingerprint || !current.EpisodeIds.SequenceEqual(plan.EpisodeIds) ||
            !current.SourceItemIds.SequenceEqual(plan.SourceItemIds))
        {
            throw new ReportingException("The reviewed Sonarr episode/file address changed. A new final review is required.", 409);
        }
        await http.SendAsync(connection, HttpMethod.Put, "api/v3/episode/monitor", new { episodeIds = plan.EpisodeIds, monitored = false }, ct).ConfigureAwait(false);
        using var result = await http.GetAsync(connection, "api/v3/episode?seriesId=" + plan.SeriesId, ct).ConfigureAwait(false);
        var confirmed = result.RootElement.Elements().Where(row => plan.EpisodeIds.Contains((int)(row.Number("id") ?? 0))).ToArray();
        if (confirmed.Length != plan.EpisodeIds.Length || confirmed.Any(row => row.Get("monitored").ValueKind != JsonValueKind.False))
        {
            throw new ReportingException("Sonarr did not confirm every selected episode is unmonitored. Verify the monitoring outcome.", 409);
        }
    }

    private static string? Normalize(string path)
    {
        var normalized = path.Replace('\\', '/');
        return normalized.StartsWith('/') && !normalized.Split('/').Contains("..") ? normalized : null;
    }
}
