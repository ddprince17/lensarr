using System.Text.Json.Nodes;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Integrations.Servarr;

/// <summary>Optional Radarr/Sonarr probing and identity-verified unmonitoring before media deletion.</summary>
/// <param name="http">Bounded provider HTTP transport with configured authentication.</param>
/// <param name="kind">The configured external provider kind.</param>
public sealed class ServarrConnector(PlatformHttp http, ProviderKind kind) : PlatformConnector(http), IEpisodeMonitoringConnector
{
    /// <inheritdoc />
    public override ProviderKind Kind => kind;

    /// <inheritdoc />
    public override async Task<ProbeResult> ProbeAsync(Connection c, CancellationToken ct)
    {
        var status = await Http.GetAsync<PlatformVersionResponse>(c, "api/v3/system/status", ct).ConfigureAwait(false);
        return new ProbeResult(c.BaseUrl.TrimEnd('/').ToLowerInvariant(), status.Version, [], []);
    }

    /// <inheritdoc />
    public override async Task<ConnectorSnapshot> ReadAsync(Connection c, DateTimeOffset? since, CancellationToken ct) =>
        new()
        {
            Probe = await ProbeAsync(c, ct).ConfigureAwait(false)
        };

    /// <inheritdoc />
    public override async Task UnmonitorAsync(Connection c, SourceItem item, CancellationToken ct)
    {
        var type = Kind == ProviderKind.Radarr ? "movie" : "series";
        var provider = Kind == ProviderKind.Radarr ? "tmdb" : "tvdb";
        if (!item.ProviderIds.TryGetValue(provider, out var providerId))
        {
            throw new ReportingException($"{Kind} cannot match this item without a {provider} ID.");
        }
        using var catalog = await Http.GetAsync(c, "api/v3/" + type, ct).ConfigureAwait(false);
        var matches = catalog.RootElement.Elements().Where(x => x.Text(provider + "Id") == providerId).ToArray();
        if (matches.Length != 1)
        {
            throw new ReportingException($"{Kind} did not find exactly one matching {type}.");
        }
        // The manager connection is explicitly associated with this media server.
        // PUT the original resource so unrelated options are preserved.
        var resource = JsonNode.Parse(matches[0].GetRawText())!;
        resource["monitored"] = false;
        await Http.SendAsync(c, HttpMethod.Put, "api/v3/" + type + "/" + E(matches[0].RequiredId("id")), resource, ct).ConfigureAwait(false);
    }
    /// <inheritdoc />
    public Task<EpisodeMonitoringPlan> ReviewEpisodesAsync(Connection connection, SourceItem series, SourceItem[] episodes, CancellationToken ct) =>
        new ServarrEpisodeMonitoring(Http).ReviewAsync(connection, series, episodes, ct);

    /// <inheritdoc />
    public Task UnmonitorEpisodesAsync(Connection connection, SourceItem series, SourceItem[] episodes, EpisodeMonitoringPlan plan, CancellationToken ct) =>
        new ServarrEpisodeMonitoring(Http).ApplyAsync(connection, series, episodes, plan, ct);

}
