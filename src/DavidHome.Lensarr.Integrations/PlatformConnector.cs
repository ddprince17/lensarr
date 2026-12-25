using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Integrations;

/// <summary>Default platform capabilities; unsupported destructive operations fail explicitly.</summary>
/// <param name="http">Bounded provider HTTP transport with configured authentication.</param>
public abstract class PlatformConnector(PlatformHttp http) : IPlatformConnector
{
    /// <summary>The shared bounded provider HTTP transport.</summary>
    protected PlatformHttp Http { get; } = http ?? throw new ArgumentNullException(nameof(http));
    /// <summary>The external provider implemented by the adapter.</summary>
    public abstract ProviderKind Kind { get; }
    /// <summary>Probes the configured provider identity and capabilities.</summary>
    /// <param name="connection">The configured source connection with its upstream identity and credentials.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>Probes the configured provider identity and capabilities.</returns>
    public abstract Task<ProbeResult> ProbeAsync(Connection connection, CancellationToken cancellationToken);
    /// <summary>Imports a complete provider snapshot without changing upstream media.</summary>
    /// <param name="connection">The configured source connection with its upstream identity and credentials.</param>
    /// <param name="since">The prior import checkpoint; adapters may overlap or perform full imports for reliability.</param>
    /// <param name="cancellationToken">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>Imports a complete provider snapshot without changing upstream media.</returns>
    public abstract Task<ConnectorSnapshot> ReadAsync(Connection connection, DateTimeOffset? since, CancellationToken cancellationToken);
    /// <summary>Returns no active playback for adapters that do not represent media servers.</summary>
    /// <param name="c">The configured source connection with its upstream identity and credentials.</param>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>Returns no active playback for adapters that do not represent media servers.</returns>
    public virtual Task<ActivePlayback[]> ActiveAsync(Connection c, CancellationToken ct) => Task.FromResult(Array.Empty<ActivePlayback>());
    /// <summary>Returns no live observations for adapters without media-server session APIs.</summary>
    /// <param name="c">The configured source connection with its upstream identity and credentials.</param>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>Returns no live observations for adapters without media-server session APIs.</returns>
    public virtual Task<PlaybackObservation[]> ObserveAsync(Connection c, CancellationToken ct) => Task.FromResult(Array.Empty<PlaybackObservation>());
    /// <summary>Rejects fresh deletion verification unless a media-server adapter implements it.</summary>
    /// <param name="c">The configured source connection with its upstream identity and credentials.</param>
    /// <param name="item">The catalog title or source item being evaluated or verified.</param>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>Rejects fresh deletion verification unless a media-server adapter implements it.</returns>
    public virtual Task<ConnectorSnapshot> ReadForDeletionAsync(Connection c, SourceItem item, CancellationToken ct) => throw new ReportingException("This connection cannot verify media for deletion.");
    /// <summary>Rejects usage verification unless a media-server adapter implements it.</summary>
    /// <param name="c">The configured source connection with its upstream identity and credentials.</param>
    /// <param name="item">The catalog title or source item being evaluated or verified.</param>
    /// <param name="inventory">Freshly verified items in this title, including any episode leaves.</param>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>Rejects usage verification unless a media-server adapter implements it.</returns>
    public virtual Task<ConnectorSnapshot> ReadUsageForDeletionAsync(Connection c, SourceItem item, IReadOnlyList<SourceItem> inventory, CancellationToken ct) => throw new ReportingException("This connection cannot verify current playback history.");
    /// <summary>Rejects destructive operations on adapters without permanent media deletion support.</summary>
    /// <param name="c">The configured source connection with its upstream identity and credentials.</param>
    /// <param name="item">The catalog title or source item being evaluated or verified.</param>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>A task that completes when the operation finishes.</returns>
    public virtual Task DeleteAsync(Connection c, SourceItem item, CancellationToken ct) => throw new ReportingException("This connection cannot delete media.");
    /// <summary>Rejects acquisition changes on adapters without manager support.</summary>
    /// <param name="c">The configured source connection with its upstream identity and credentials.</param>
    /// <param name="item">The catalog title or source item being evaluated or verified.</param>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>A task that completes when the operation finishes.</returns>
    public virtual Task UnmonitorAsync(Connection c, SourceItem item, CancellationToken ct) => throw new ReportingException("This connection does not manage downloads.");

    /// <summary>Encodes one route or query component without changing the configured service root.</summary>
    /// <param name="value">Text to encode as a single provider route or query component.</param>
    /// <returns>The URI-escaped component.</returns>
    protected static string E(string value) => Uri.EscapeDataString(value);
    /// <summary>Hashes provider-scoped components into a stable import identifier.</summary>
    /// <param name="parts">Ordered, connection-scoped identity components, separated before hashing.</param>
    /// <returns>A lowercase SHA-256 identifier for the ordered components.</returns>
    protected internal static string Id(params string[] parts) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\0', parts))));
}
