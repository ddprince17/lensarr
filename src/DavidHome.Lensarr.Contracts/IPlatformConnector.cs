using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Contracts;

/// <summary>A platform adapter that preserves provider identities and normalized evidence provenance.</summary>
public interface IPlatformConnector
{
    /// <summary>The platform kind implemented by this adapter.</summary>
    ProviderKind Kind { get; }
    /// <summary>Verifies connectivity, upstream identity and currently discoverable capabilities.</summary>
    /// <param name="connection">The configured source connection with its upstream identity and credentials.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>Verified identity, optional version, supported libraries and capability warnings.</returns>
    Task<ProbeResult> ProbeAsync(Connection connection, CancellationToken cancellationToken);
    /// <summary>Reads a complete normalized import without mutating upstream media.</summary>
    /// <param name="connection">The configured source connection with its upstream identity and credentials.</param>
    /// <param name="since">The prior import checkpoint; adapters may overlap or perform full imports for reliability.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>A complete provider snapshot; partial imports must fail rather than retire missing items.</returns>
    Task<ConnectorSnapshot> ReadAsync(Connection connection, DateTimeOffset? since, CancellationToken cancellationToken);
    /// <summary>Reads currently active media so cleanup can reject items in use.</summary>
    /// <param name="connection">The configured source connection with its upstream identity and credentials.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>Active media identifiers, retaining server provenance.</returns>
    Task<ActivePlayback[]> ActiveAsync(Connection connection, CancellationToken cancellationToken);
    /// <summary>Reads live session positions for conservative pause-aware duration sampling.</summary>
    /// <param name="connection">The configured source connection with its upstream identity and credentials.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>Live session positions, users, pause state and optional completion information.</returns>
    Task<PlaybackObservation[]> ObserveAsync(Connection connection, CancellationToken cancellationToken);
    /// <summary>Refreshes one title and its owning files immediately before irreversible deletion.</summary>
    /// <param name="connection">The configured source connection with its upstream identity and credentials.</param>
    /// <param name="item">The catalog title or source item being evaluated or verified.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>Current root and leaf items and any playback evidence returned with their metadata.</returns>
    Task<ConnectorSnapshot> ReadForDeletionAsync(Connection connection, SourceItem item, CancellationToken cancellationToken);
    /// <summary>Refreshes recent history or targeted user counters immediately before deletion.</summary>
    /// <param name="connection">The configured source connection with its upstream identity and credentials.</param>
    /// <param name="item">The catalog title or source item being evaluated or verified.</param>
    /// <param name="inventory">Freshly verified items in this title, including any episode leaves.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>Current usage evidence; unavailable or ambiguous evidence must fail the operation.</returns>
    Task<ConnectorSnapshot> ReadUsageForDeletionAsync(Connection connection, SourceItem item, IReadOnlyList<SourceItem> inventory, CancellationToken cancellationToken);
    /// <summary>Permanently removes the verified source item and its files through the provider API.</summary>
    /// <param name="connection">The configured source connection with its upstream identity and credentials.</param>
    /// <param name="item">The catalog title or source item being evaluated or verified.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>A task that completes when the operation finishes.</returns>
    Task DeleteAsync(Connection connection, SourceItem item, CancellationToken cancellationToken);
    /// <summary>Disables future acquisition for exactly one verified media identity on an associated manager.</summary>
    /// <param name="connection">The configured source connection with its upstream identity and credentials.</param>
    /// <param name="item">The catalog title or source item being evaluated or verified.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>A task that completes when the operation finishes.</returns>
    Task UnmonitorAsync(Connection connection, SourceItem item, CancellationToken cancellationToken);
}
