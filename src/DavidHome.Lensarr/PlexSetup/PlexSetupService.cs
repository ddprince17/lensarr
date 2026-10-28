using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Integrations.Plex;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.PlexSetup;

/// <summary>Coordinates Plex-hosted sign-in without exposing account or server credentials to the browser.</summary>
/// <param name="client">The factory-managed typed Plex account client.</param>
/// <param name="sessions">The administrator-scoped, expiring setup session store.</param>
/// <param name="secrets">The application secret protector for credentials retained during setup.</param>
/// <param name="clock">The clock used to enforce authorization deadlines.</param>
/// <param name="connectors">The scoped provider connectors used to verify discovered server addresses.</param>
/// <param name="logger">Reports unsuccessful advertised-address probes.</param>
/// <param name="diagnostics">Removes temporary Plex credentials before logging.</param>
public sealed class PlexSetupService(PlexAccountClient client, PlexSetupSessions sessions, ISecretProtector secrets, TimeProvider clock,
    IEnumerable<IPlatformConnector> connectors, ILogger<PlexSetupService> logger, IExceptionDiagnostics diagnostics)
{
    private readonly ILogger<PlexSetupService> _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    private readonly IExceptionDiagnostics _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
    private readonly PlexAccountClient _client = client ?? throw new ArgumentNullException(nameof(client));
    private readonly PlexSetupSessions _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
    private readonly ISecretProtector _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
    private readonly TimeProvider _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    private readonly IPlatformConnector _plex = (connectors ?? throw new ArgumentNullException(nameof(connectors))).Single(connector => connector.Kind == ProviderKind.Plex);

    /// <summary>Starts a new setup session, replacing any previous attempt by this administrator.</summary>
    /// <param name="owner">The authenticated local administrator's stable account identifier.</param>
    /// <param name="connectionId">The stable identifier of the connection being configured.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>A Plex-hosted authorization URL and an opaque setup identifier.</returns>
    public async Task<PlexSetupChallenge> StartAsync(string owner, string connectionId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        if (string.IsNullOrWhiteSpace(connectionId) || connectionId.Length > 100 ||
            connectionId.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')))
        {
            throw new ReportingException("A valid connection identifier is required to start Plex sign-in.");
        }
        var clientIdentifier = "lensarr-" + connectionId;
        var pin = await _client.CreatePinAsync(clientIdentifier, ct);
        var deadline = _clock.GetUtcNow().AddMinutes(10);
        var expiresAt = pin.ExpiresAt is { } expiry && expiry < deadline ? expiry : deadline;
        if (pin.Id <= 0 || string.IsNullOrWhiteSpace(pin.Code) || expiresAt <= _clock.GetUtcNow())
        {
            throw new ReportingException("Plex returned an invalid or expired sign-in challenge.", 502);
        }
        var session = new PlexSetupSession(connectionId, clientIdentifier, pin.Id, pin.Code, expiresAt);
        _sessions.Set(owner, session);
        // Plex uses this context as X-Plex-Product when claiming the PIN.
        var url = "https://app.plex.tv/auth#?clientID=" + Uri.EscapeDataString(clientIdentifier) +
            "&code=" + Uri.EscapeDataString(pin.Code) + "&context%5Bdevice%5D%5Bproduct%5D=" + Uri.EscapeDataString(PlexAccountClient.ProductName);
        return new PlexSetupChallenge(session.Id, url, expiresAt);
    }

    /// <summary>Checks sign-in progress and discovers owned servers once authorization completes.</summary>
    /// <param name="owner">The authenticated administrator who started this attempt.</param>
    /// <param name="id">The opaque setup identifier.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>Progress and safe server choices without either kind of Plex token.</returns>
    public async Task<PlexSetupStatus> CheckAsync(string owner, string id, CancellationToken ct)
    {
        var session = _sessions.Get(owner, id);
        if (Interlocked.CompareExchange(ref session.Checking, 1, 0) != 0)
        {
            throw new ReportingException("A Plex sign-in check is already in progress.", 409);
        }
        try
        {
            if (session.Servers is null)
            {
                if (session.AccountTokenCiphertext is null)
                {
                    var pin = await _client.CheckPinAsync(session.ClientIdentifier, session.PinId, session.PinCode, ct);
                    if (pin.Id != session.PinId || pin.Code != session.PinCode)
                    {
                        throw new ReportingException("Plex returned a different sign-in challenge.", 502);
                    }
                    if (string.IsNullOrWhiteSpace(pin.AuthToken))
                    {
                        return new PlexSetupStatus("waiting", session.ExpiresAt, []);
                    }
                    session.AccountTokenCiphertext = _secrets.Protect(pin.AuthToken);
                }
                var resources = await _client.GetResourcesAsync(session.ClientIdentifier, _secrets.Unprotect(session.AccountTokenCiphertext), ct);
                session.Servers =
                [
                    .. resources
                        .Where(resource => resource is not null && resource.Owned &&
                                           resource.Provides.Split(',').Any(capability => capability.Trim().Equals("server", StringComparison.OrdinalIgnoreCase)) &&
                                           !string.IsNullOrWhiteSpace(resource.AccessToken) && !string.IsNullOrWhiteSpace(resource.ClientIdentifier))
                        .DistinctBy(resource => resource.ClientIdentifier, StringComparer.Ordinal)
                        .Select(resource => new PlexSetupServer(resource.ClientIdentifier, resource.Name, _secrets.Protect(resource.AccessToken!),
                        [
                            .. resource.Connections.Where(address => address is not null && ValidAddress(address.Uri))
                                .Select(address => address with { Uri = address.Uri.TrimEnd('/') })
                                .OrderBy(address => address.Relay).ThenByDescending(address => address.Local)
                                .ThenByDescending(address => address.Uri.StartsWith("https:", StringComparison.OrdinalIgnoreCase))
                                .DistinctBy(address => address.Uri, StringComparer.OrdinalIgnoreCase)
                        ]))
                        .Where(server => server.Connections.Length > 0).OrderBy(server => server.Name, StringComparer.OrdinalIgnoreCase)
                ];
            }
            _sessions.Get(owner, id); // Expiry or cancellation during an upstream call must still take effect.
            return new PlexSetupStatus("ready", session.ExpiresAt,
                [.. session.Servers.Select(server => new PlexServerChoice(server.Id, server.Name, server.Connections))]);
        }
        finally
        {
            Volatile.Write(ref session.Checking, 0);
        }
    }

    /// <summary>Discards a setup attempt and its temporary credentials without changing any connection.</summary>
    /// <param name="owner">The authenticated administrator who started this attempt.</param>
    /// <param name="id">The opaque setup identifier.</param>
    public void Cancel(string owner, string id) => _sessions.Remove(owner, id);

    /// <summary>Finds an advertised address reachable from this host and verifies the selected server identity.</summary>
    /// <param name="owner">The authenticated administrator who started setup.</param>
    /// <param name="id">The opaque setup identifier.</param>
    /// <param name="serverId">The selected owned server's stable identifier.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>A working server address and its available media libraries.</returns>
    public async Task<PlexServerSelection> SelectAsync(string owner, string id, string serverId, CancellationToken ct)
    {
        var session = _sessions.Get(owner, id);
        var server = session.Servers?.FirstOrDefault(candidate => candidate.Id == serverId) ??
            throw new ReportingException("Choose an owned Plex server after completing sign-in.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(25));
        foreach (var address in server.Connections.Take(6))
        {
            if (deadline.IsCancellationRequested)
            {
                ct.ThrowIfCancellationRequested();
                break;
            }
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
            attempt.CancelAfter(TimeSpan.FromSeconds(5));
            var connection = new Connection
            {
                Id = session.ConnectionId,
                Kind = ProviderKind.Plex,
                BaseUrl = address.Uri,
                SecretCiphertext = server.SecretCiphertext,
                PlexAccountSecretCiphertext = session.AccountTokenCiphertext,
                ServerIdentity = server.Id
            };
            ProbeResult probe;
            try
            {
                probe = await _plex.ProbeAsync(connection, attempt.Token);
            }
            catch (Exception exception) when (exception is HttpRequestException or ReportingException ||
                exception is OperationCanceledException && !ct.IsCancellationRequested)
            {
                _logger.LogInformation(_diagnostics.Sanitize(exception, connection),
                    "Advertised Plex address {AddressKind} could not be reached for connection {ConnectionId}; trying the next address.",
                    address.Relay ? "relay" : address.Local ? "local" : "remote", connection.Id);
                continue;
            }
            if (probe.ServerIdentity == server.Id)
            {
                _sessions.Get(owner, id);
                return new PlexServerSelection(address.Uri, probe.Libraries);
            }
        }
        throw new ReportingException("No advertised address could reach this Plex server. Enter a Base URL reachable from the application, then test and save the connection.", 502);
    }

    internal (string SecretCiphertext, string AccountSecretCiphertext, string ServerIdentity) Credential(string owner, string id, string connectionId, string serverId)
    {
        var session = _sessions.Get(owner, id);
        if (session.ConnectionId != connectionId)
        {
            throw new ReportingException("Plex sign-in belongs to a different connection.", 409);
        }
        var server = session.Servers?.FirstOrDefault(candidate => candidate.Id == serverId) ??
            throw new ReportingException("Choose an owned Plex server after completing sign-in.");
        return (server.SecretCiphertext, session.AccountTokenCiphertext ?? throw new ReportingException("Start Plex sign-in again.", 410), server.Id);
    }

    private static bool ValidAddress(string address) => Uri.TryCreate(address, UriKind.Absolute, out var uri) &&
        uri.Scheme is "http" or "https" && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0;
}
