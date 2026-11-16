using System.Security.Claims;
using Asp.Versioning;
using DavidHome.Lensarr.Api;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.PlexSetup;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.Lensarr.Controllers;

/// <summary>Connections API actions with explicit authorization and injected services.</summary>
/// <param name="gate">The shared gate serializing operations that affect deletion decisions.</param>
/// <param name="store">Transactional application document persistence.</param>
/// <param name="runtime">Immutable demo and production runtime flags.</param>
/// <param name="cleanup">Reviewed cleanup workflows and audit operations.</param>
/// <param name="sync">Scoped provider synchronization and probes.</param>
/// <param name="secrets">Persistent application secret protection.</param>
/// <param name="libraryAccess">Transactional derived account permissions.</param>
/// <param name="plexSetup">The scoped Plex sign-in coordinator supplying server credentials.</param>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/connections")]
public sealed class ConnectionsController(
    OperationGate gate,
    IReportingStore store,
    ReportingRuntime runtime,
    CleanupService cleanup,
    SyncService sync,
    ISecretProtector secrets,
    PlexSetupService plexSetup, LibraryAccessService libraryAccess) : ReportingControllerBase
{
    private readonly OperationGate _gate = gate ?? throw new ArgumentNullException(nameof(gate));
    private readonly IReportingStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly ReportingRuntime _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
    private readonly CleanupService _cleanup = cleanup ?? throw new ArgumentNullException(nameof(cleanup));
    private readonly SyncService _sync = sync ?? throw new ArgumentNullException(nameof(sync));
    private readonly ISecretProtector _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
    private readonly PlexSetupService _plexSetup = plexSetup ?? throw new ArgumentNullException(nameof(plexSetup));

    /// <summary>Lists configured provider connections without their stored credentials.</summary>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpGet]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> ListAsync(CancellationToken ct)
    {
        return Ok((await _store.ReadAllAsync<Connection>(ct)).Select(ApiResponseMapping.ConnectionDto));
    }

    /// <summary>Updates or disables a configured connection while retaining historical provenance.</summary>
    /// <param name="id">The stable identifier of the account, connection, rule or cleanup plan.</param>
    /// <param name="input">The validated request body supplied by the caller.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpPut("{id}")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> SaveConnectionAsync([FromRoute] string id, [FromBody] ConnectionInput input, CancellationToken ct)
    {
        if (_runtime.DemoMode)
        {
            throw new ReportingException("Connection changes are disabled in the isolated demo.");
        }
        ApiValidation.ValidateUrl(input.BaseUrl);
        if (!Enum.IsDefined(input.Kind) || input.Name?.Length > 100 || input.BaseUrl.Length > 2000 ||
            input.HistoryImportDays is < 1 or > 36500 || input.HistoryReliableSince > DateTimeOffset.UtcNow)
        {
            throw new ReportingException("Invalid connection name, provider, history window or coverage date.");
        }
        if (input.EstimateWatchTime && input.Kind is not (ProviderKind.Plex or ProviderKind.Jellyfin))
        {
            throw new ReportingException("Watch-time estimates are supported only for Plex and Jellyfin connections.");
        }
        foreach (var root in input.StorageRoots)
        {
            if (AssetIdentity.Normalize(root.Prefix) is null || string.IsNullOrWhiteSpace(root.StorageId) || root.StorageId.Length > 80 || root.StorageId.Contains(':'))
            {
                throw new ReportingException("Storage roots require an absolute prefix and a storage ID without colons.");
            }
        }
        using var lease = await _gate.EnterAsync(ct);
        var store = _store;
        var c = await store.ReadAsync<Connection>(id, ct) ?? new Connection { Id = id, Kind = input.Kind };
        if (c.Kind != input.Kind)
        {
            throw new ReportingException("Create a new connection to change its platform type.");
        }
        var all = await store.ReadAllAsync<Connection>(ct);
        // Validate sharing choices before any provider calls; commit peer changes together after probing succeeds.
        SharedMediaGroups.Update(c, input.SharedMediaConnectionIds, all);
        var associated = string.IsNullOrWhiteSpace(input.MediaServerConnectionId) ? null : all.FirstOrDefault(x => x.Id == input.MediaServerConnectionId &&
            x.Kind is ProviderKind.Plex or ProviderKind.Jellyfin);
        if (input.Kind == ProviderKind.Tautulli && associated?.Kind != ProviderKind.Plex ||
            input.Kind is ProviderKind.Radarr or ProviderKind.Sonarr && associated is null)
        {
            throw new ReportingException("Associate this provider with its media server first.");
        }
        if (input.Enabled && all.Any(x => x.Id != id && x.Enabled && x.Kind == input.Kind &&
            (x.BaseUrl.TrimEnd('/').Equals(input.BaseUrl.TrimEnd('/'), StringComparison.OrdinalIgnoreCase) ||
                input.Kind is ProviderKind.Tautulli or ProviderKind.Radarr or ProviderKind.Sonarr && x.MediaServerConnectionId == associated?.Id)))
        {
            throw new ReportingException("This provider or history source is already connected. Duplicate imports are disabled.");
        }
        c.Name = string.IsNullOrWhiteSpace(input.Name) ? DefaultConnectionName(input.Kind, id, all) : input.Name.Trim();
        if (c.BaseUrl != input.BaseUrl.TrimEnd('/') || c.MediaServerConnectionId != associated?.Id)
        {
            if (c.LastSuccessfulSync.HasValue)
            {
                throw new ReportingException("An imported connection cannot be pointed at a different server. Disable it and create a new one.");
            }
        }
        c.BaseUrl = input.BaseUrl.TrimEnd('/');
        c.Enabled = input.Enabled;
        c.MediaServerConnectionId = associated?.Id;
        if (c.Kind == ProviderKind.Jellyfin)
        {
            var backfill = !c.LibraryIds.ToHashSet().SetEquals(input.LibraryIds) || input.HistoryImportDays > c.HistoryImportDays;
            if (backfill)
            {
                c.ActivityHistoryVersion = 0;
            }

            if (backfill || !c.ImportPlaybackReporting && input.ImportPlaybackReporting)
            {
                c.PlaybackHistoryVersion = 0;
            }
        }
        c.LibraryIds = [.. input.LibraryIds.Distinct()];
        c.StorageRoots = input.StorageRoots;
        c.HistoryReliableSince = input.HistoryReliableSince;
        c.DeletionEnabled = input.DeletionEnabled && c.Kind is ProviderKind.Plex or ProviderKind.Jellyfin;
        c.UnmonitorBeforeDelete = input.UnmonitorBeforeDelete;
        c.LegacyQueryApiKey = input.LegacyQueryApiKey;
        c.ImportPlaybackReporting = input.ImportPlaybackReporting;
        c.HistoryImportDays = input.HistoryImportDays;
        c.EstimateWatchTime = input.EstimateWatchTime;
        string? selectedServerIdentity = null;
        if (input.PlexSetupId is not null || input.PlexServerId is not null)
        {
            if (c.Kind != ProviderKind.Plex || string.IsNullOrWhiteSpace(input.PlexSetupId) || string.IsNullOrWhiteSpace(input.PlexServerId) ||
                !string.IsNullOrWhiteSpace(input.Secret))
            {
                throw new ReportingException("Choose a Plex server through sign-in or enter a manual credential.");
            }
            var owner = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? throw new ReportingException("Sign in again to set up Plex.", 401);
            var credential = _plexSetup.Credential(owner, input.PlexSetupId, id, input.PlexServerId);
            if (c.ServerIdentity is not null && c.ServerIdentity != credential.ServerIdentity)
            {
                throw new ReportingException("Choose the original Plex server or create a new connection to preserve history provenance.");
            }
            c.SecretCiphertext = credential.SecretCiphertext;
            c.PlexAccountSecretCiphertext = credential.AccountSecretCiphertext;
            selectedServerIdentity = credential.ServerIdentity;
        }
        else if (!string.IsNullOrEmpty(input.Secret))
        {
            c.SecretCiphertext = _secrets.Protect(input.Secret.Trim());
            c.PlexAccountSecretCiphertext = null;
        }
        if (c.Enabled && c.SecretCiphertext.Length == 0)
        {
            throw new ReportingException("Provide an API credential for this connection.");
        }
        if (c.Enabled)
        {
            var probe = await _sync.Adapter(c).ProbeAsync(c, ct);
            if (selectedServerIdentity is not null && probe.ServerIdentity != selectedServerIdentity)
            {
                throw new ReportingException("The URL identifies a different Plex server than the one selected during sign-in.");
            }
            if (c.ServerIdentity is not null && c.ServerIdentity != probe.ServerIdentity)
            {
                throw new ReportingException("This URL now identifies a different server. Create a new connection to preserve history provenance.");
            }
            if (c.Kind is ProviderKind.Plex or ProviderKind.Jellyfin && all.Any(x => x.Id != c.Id && x.Enabled && x.Kind == c.Kind && x.ServerIdentity == probe.ServerIdentity))
            {
                throw new ReportingException("This media-server identity is already imported.");
            }
            if (c.Kind == ProviderKind.Tautulli && probe.ServerIdentity != associated?.ServerIdentity)
            {
                throw new ReportingException("Tautulli does not monitor the selected Plex server.");
            }
            if (c.Kind is ProviderKind.Plex or ProviderKind.Jellyfin && c.LibraryIds.Except(probe.Libraries.Select(x => x.Id)).Any())
            {
                throw new ReportingException("Selected library IDs do not exist on this media server.");
            }
            c.ServerIdentity = probe.ServerIdentity;
            c.Version = probe.Version;
            c.Warnings = probe.Warnings;
        }
        else if (selectedServerIdentity is not null)
        {
            c.ServerIdentity = selectedServerIdentity;
        }
        // A change to scope or credentials requires a fresh import before cleanup.
        c.LastSuccessfulSync = null;
        var sharing = SharedMediaGroups.Update(c, input.SharedMediaConnectionIds, all);
        var accessChanges = sharing.Select(ModelJson.Change).Append(ModelJson.Change(new AuditEntry
        {
            At = DateTimeOffset.UtcNow,
            Actor = Actor,
            Action = "connection.updated",
            Detail = c.Name
        })).ToList();
        await libraryAccess.ReconcileAsync(accessChanges, ct);
        await store.CommitAsync(accessChanges, ct);
        if (input.PlexSetupId is not null)
        {
            _plexSetup.Cancel(User.FindFirstValue(ClaimTypes.NameIdentifier)!, input.PlexSetupId);
        }
        return Ok(ApiResponseMapping.ConnectionDto(sharing.Single(connection => connection.Id == c.Id)));
    }

    /// <summary>Probes one configured provider without changing its imported snapshot.</summary>
    /// <param name="id">The stable identifier of the account, connection, rule or cleanup plan.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpPost("{id}/probe")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> ProbeAsync([FromRoute] string id, CancellationToken ct)
    {
        if (_runtime.DemoMode)
        {
            throw new ReportingException("Provider probes are disabled in the isolated demo.");
        }
        var c = await _store.ReadAsync<Connection>(id, ct) ?? throw new ReportingException("Connection not found.", 404);
        return Ok(await _sync.Adapter(c).ProbeAsync(c, ct));
    }

    /// <summary>Updates or disables a configured connection while retaining historical provenance.</summary>
    /// <param name="id">The stable identifier of the account, connection, rule or cleanup plan.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpDelete("{id}")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> DisableAsync([FromRoute] string id, CancellationToken ct)
    {
        using var lease = await _gate.EnterAsync(ct);
        var store = _store;
        var c = await store.ReadAsync<Connection>(id, ct) ?? throw new ReportingException("Connection not found.", 404);
        // Retain historical provenance; disabling removes it from active reporting.
        c.Enabled = false;
        c.DeletionEnabled = false;
        var changes = new List<StoredChange> { ModelJson.Change(c), ModelJson.Change(new AuditEntry
        {
            At = DateTimeOffset.UtcNow, Actor = Actor, Action = "connection.disabled", Detail = c.Name
        }) };
        await libraryAccess.ReconcileAsync(changes, ct);
        await store.CommitAsync(changes, ct);
        return Ok();
    }

    private static string DefaultConnectionName(ProviderKind kind, string id, IEnumerable<Connection> connections)
    {
        var names = connections.Where(x => x.Id != id).Select(x => x.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var platform = kind.ToString();
        var name = platform;
        for (var number = 2; names.Contains(name); number++)
        {
            name = $"{platform} {number}";
        }
        return name;
    }
}
