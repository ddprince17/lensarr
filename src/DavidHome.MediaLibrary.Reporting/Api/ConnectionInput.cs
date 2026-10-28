using System.Text.Json.Serialization;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Api;

/// <summary>Editable platform connection configuration; blank secrets preserve saved credentials.</summary>
/// <param name="Kind">The external provider kind configured by this connection.</param>
/// <param name="Name">An optional display name; blank names use the next available platform name.</param>
/// <param name="BaseUrl">The configured HTTP(S) service root, including any path prefix.</param>
/// <param name="Secret">The submitted provider credential; a blank update preserves the stored secret.</param>
/// <param name="Enabled">Whether this connection participates in current imports and reporting.</param>
/// <param name="MediaServerConnectionId">The associated media-server connection identifier.</param>
/// <param name="LibraryIds">Selected library identifiers; an empty selection means all applicable libraries.</param>
/// <param name="StorageRoots">Reviewed server-path mappings to shared storage identities.</param>
/// <param name="HistoryReliableSince">The optional administrator-confirmed earliest reliable history date; missing coverage remains informational.</param>
/// <param name="DeletionEnabled">Whether an administrator explicitly enabled deletion through this connection.</param>
/// <param name="UnmonitorBeforeDelete">Whether associated acquisition monitoring must be disabled before deletion.</param>
/// <param name="LegacyQueryApiKey">Whether Tautulli requires its credential in the query instead of a header.</param>
/// <param name="ImportPlaybackReporting">Whether to import the optional Jellyfin Playback Reporting plugin.</param>
/// <param name="HistoryImportDays">The configured maximum historical import lookback in days.</param>
/// <param name="PlexSetupId">An optional, administrator-scoped authorization attempt supplying the Plex credential.</param>
/// <param name="PlexServerId">The owned Plex server selected during that authorization attempt.</param>
/// <param name="EstimateWatchTime">Whether to include Plex native-play runtime estimates or matched Jellyfin playback-activity intervals.</param>
/// <param name="SharedMediaConnectionIds">Other Plex/Jellyfin connections sharing the same media assets; null preserves existing membership.</param>
public record ConnectionInput(
    ProviderKind Kind,
    string? Name,
    [property: JsonRequired] string BaseUrl,
    string? Secret,
    bool Enabled,
    string? MediaServerConnectionId,
    [property: JsonRequired] string[] LibraryIds,
    [property: JsonRequired] List<StorageRoot> StorageRoots,
    DateTimeOffset? HistoryReliableSince,
    bool DeletionEnabled,
    bool UnmonitorBeforeDelete,
    bool LegacyQueryApiKey,
    bool ImportPlaybackReporting = true,
    int HistoryImportDays = 3650,
    string? PlexSetupId = null,
    string? PlexServerId = null,
    bool EstimateWatchTime = false,
    string[]? SharedMediaConnectionIds = null);
