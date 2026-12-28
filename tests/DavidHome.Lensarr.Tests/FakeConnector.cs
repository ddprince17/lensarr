using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

internal sealed class FakeConnector(ProviderKind kind) : IPlatformConnector, IEpisodeMonitoringConnector
{
    public ProviderKind Kind => kind;
    public ConnectorSnapshot Snapshot { get; set; } = new();
    public SourceItem[] Verified { get; set; } = [];
    public List<UsageCounter> MetadataCounters { get; set; } = [];
    public ConnectorSnapshot Usage { get; set; } = new();
    public ActivePlayback[] Active { get; set; } = [];
    public Exception? ReadFailure { get; set; }
    public Exception? VerificationFailure { get; set; }
    public Func<CancellationToken, Task<ConnectorSnapshot>>? Read { get; set; }
    public Exception? DeleteFailure { get; set; }
    public Exception? ObservationFailure { get; set; }
    public PlaybackObservation[] Observations { get; set; } = [];
    public Func<CancellationToken, Task>? Delete { get; set; }
    public int Deletes { get; private set; }
    public List<string> DeletedIds { get; } = [];
    public int Unmonitors { get; private set; }
    public int SelectiveUnmonitors { get; private set; }
    public string EpisodeMappingFingerprint { get; set; } = "verified";
    public Func<CancellationToken, Task>? Unmonitor { get; set; }
    public Exception? UnmonitorFailure { get; set; }
    public Func<Connection, CancellationToken, Task<ProbeResult>>? Probe { get; set; }
    public Task<ProbeResult> ProbeAsync(Connection c, CancellationToken ct) => Probe is not null ? Probe(c, ct) : Task.FromResult(new ProbeResult(c.ServerIdentity ?? "test-server", "1", [], []));
    public Task<ConnectorSnapshot> ReadAsync(Connection c, DateTimeOffset? since, CancellationToken ct) =>
        Read is not null ? Read(ct) : ReadFailure is null ? Task.FromResult(Snapshot) : Task.FromException<ConnectorSnapshot>(ReadFailure);
    public Task<ActivePlayback[]> ActiveAsync(Connection c, CancellationToken ct) => Task.FromResult(Active);
    public Task<PlaybackObservation[]> ObserveAsync(Connection c, CancellationToken ct) => ObservationFailure is null ?
        Task.FromResult(Observations) : Task.FromException<PlaybackObservation[]>(ObservationFailure);
    public Task<ConnectorSnapshot> ReadForDeletionAsync(Connection c, SourceItem item, CancellationToken ct) => VerificationFailure is null ?
        Task.FromResult(new ConnectorSnapshot
        {
            Items = Verified.Where(source => source.ConnectionId == c.Id && (source.Id == item.Id ||
                item.Kind == MediaKind.Series && source.SeriesExternalId == item.ExternalId)).ToList(),
            Counters = MetadataCounters
        }) :
        Task.FromException<ConnectorSnapshot>(VerificationFailure);
    public Task<ConnectorSnapshot> ReadUsageForDeletionAsync(Connection c, SourceItem item, IReadOnlyList<SourceItem> inventory, CancellationToken ct) => Task.FromResult(Usage);
    public Task DeleteAsync(Connection c, SourceItem item, CancellationToken ct)
    {
        Deletes++;
        DeletedIds.Add(item.ExternalId);
        if (Delete is not null)
        {
            return Delete(ct);
        }
        return DeleteFailure is null ? Task.CompletedTask : Task.FromException(DeleteFailure);
    }
    public Task UnmonitorAsync(Connection c, SourceItem item, CancellationToken ct)
    {
        Unmonitors++;
        if (Unmonitor is not null)
        {
            return Unmonitor(ct);
        }
        return UnmonitorFailure is null ? Task.CompletedTask : Task.FromException(UnmonitorFailure);
    }
    public Task<EpisodeMonitoringPlan> ReviewEpisodesAsync(Connection connection, SourceItem series, SourceItem[] episodes, CancellationToken ct) =>
        Task.FromResult(new EpisodeMonitoringPlan
        {
            SeriesTvdbId = series.ProviderIds.GetValueOrDefault("tvdb") ?? "",
            SeriesId = 1,
            SourceItemIds = episodes.Select(episode => episode.Id).Order().ToArray(),
            EpisodeIds = episodes.Select(episode => episode.EpisodeNumber!.Value).Order().ToArray(),
            Fingerprint = EpisodeMappingFingerprint
        });

    public Task UnmonitorEpisodesAsync(Connection connection, SourceItem series, SourceItem[] episodes, EpisodeMonitoringPlan plan, CancellationToken ct)
    {
        SelectiveUnmonitors++;
        Unmonitors++;
        if (Unmonitor is not null)
        {
            return Unmonitor(ct);
        }
        return UnmonitorFailure is null ? Task.CompletedTask : Task.FromException(UnmonitorFailure);
    }

}
