using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Contracts;

/// <summary>Reviews and applies finite episode monitoring without changing whole-series monitoring.</summary>
public interface IEpisodeMonitoringConnector
{
    /// <summary>Resolves an exact parent identity and complete selected episode/file membership.</summary>
    /// <param name="connection">The explicitly associated Sonarr destination.</param>
    /// <param name="series">The actual media-server series root.</param>
    /// <param name="episodes">The complete, frozen selected episodes on that server.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>Exact immutable operation addresses for final review.</returns>
    Task<EpisodeMonitoringPlan> ReviewEpisodesAsync(Connection connection, SourceItem series, SourceItem[] episodes, CancellationToken ct);

    /// <summary>Revalidates the exact reviewed mapping and unmonitors only those episode identifiers.</summary>
    /// <param name="connection">The explicitly associated Sonarr destination.</param>
    /// <param name="series">The verified media-server parent series.</param>
    /// <param name="episodes">The reviewed selected media-server episodes.</param>
    /// <param name="plan">The exact addresses captured in final authorization.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>A task completing after the manager acknowledges the finite change.</returns>
    Task UnmonitorEpisodesAsync(Connection connection, SourceItem series, SourceItem[] episodes, EpisodeMonitoringPlan plan, CancellationToken ct);
}
