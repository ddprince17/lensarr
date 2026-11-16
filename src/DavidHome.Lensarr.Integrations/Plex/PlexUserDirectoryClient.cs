using System.Globalization;
using System.Net.Http.Json;
using System.Net.Mail;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Integrations.Plex;

/// <summary>Factory-managed typed client for the Plex owner's account and server-sharing directory.</summary>
/// <param name="client">The bounded client configured for Plex's fixed account service.</param>
/// <param name="secrets">Protection for server and optional owner credentials.</param>
public sealed class PlexUserDirectoryClient(HttpClient client, ISecretProtector secrets)
{
    private readonly HttpClient _client = client ?? throw new ArgumentNullException(nameof(client));
    private readonly ISecretProtector _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
    private static readonly JsonSerializerOptions ResponseOptions = new(JsonSerializerDefaults.Web) { RespectNullableAnnotations = true };

    /// <summary>Reads visible account identities and verifies ownership before mapping the local owner account.</summary>
    /// <param name="connection">The configured Plex server and its protected credentials.</param>
    /// <param name="serverIdentity">The server identity freshly reported by PMS.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>Only directory identities and sharing identifiers; no account or sharing tokens.</returns>
    public async Task<PlexUserDirectory> ReadAsync(Connection connection, string serverIdentity, CancellationToken ct)
    {
        var token = _secrets.Unprotect(connection.PlexAccountSecretCiphertext ?? connection.SecretCiphertext);
        using var ownerRequest = Request(connection, "api/v2/user", token, "application/json");
        using var ownerResponse = await SendAsync(ownerRequest, ct).ConfigureAwait(false);
        PlexAccountProfile owner;
        try
        {
            owner = await ownerResponse.Content.ReadFromJsonAsync<PlexAccountProfile>(ResponseOptions, ct).ConfigureAwait(false) ??
                throw new ReportingException("Plex returned an empty account profile.", 502);
        }
        catch (JsonException exception)
        {
            throw new ReportingException("Plex returned an incompatible account profile.", 502, exception);
        }
        if (owner.Id <= 0)
        {
            throw new ReportingException("Plex returned an account profile without an identity.", 502);
        }
        using var resourcesRequest = Request(connection, "api/v2/resources?includeHttps=1", token, "application/json");
        using var resourcesResponse = await SendAsync(resourcesRequest, ct).ConfigureAwait(false);
        PlexResource[] resources;
        try
        {
            resources = await resourcesResponse.Content.ReadFromJsonAsync<PlexResource[]>(ResponseOptions, ct).ConfigureAwait(false) ?? [];
        }
        catch (JsonException exception)
        {
            throw new ReportingException("Plex returned an incompatible server directory.", 502, exception);
        }
        if (!resources.Any(resource => resource is not null && resource.Owned && resource.ClientIdentifier == serverIdentity &&
            resource.Provides.Split(',').Any(capability => capability.Trim() == "server")))
        {
            throw new ReportingException("The Plex account credential does not identify this server's owner.", 403);
        }

        var ownerId = owner.Id.ToString(CultureInfo.InvariantCulture);
        var identity = new PlexDirectoryUser(ownerId, Name(ownerId, owner.FriendlyName, owner.Title, owner.Username), Email(owner.Email), false, owner.Thumb);
        var users = new Dictionary<string, PlexDirectoryUser> { [ownerId] = identity };
        var permissionUsers = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (var path in new[] { "api/users", "api/home/users" })
        {
            var document = await ReadXmlAsync(connection, path, token, ct).ConfigureAwait(false);
            foreach (var row in document.Descendants().Where(element => element.Name.LocalName.Equals("User", StringComparison.OrdinalIgnoreCase)))
            {
                var id = row.Attribute("id")?.Value;
                if (string.IsNullOrWhiteSpace(id) || id == ownerId)
                {
                    continue;
                }
                // Prefer the unrestricted directory policy only when both views agree.
                if (!permissionUsers.ContainsKey(id) || row.Attributes().Any(attribute => attribute.Name.LocalName.StartsWith("filter", StringComparison.Ordinal) && attribute.Value.Length > 0))
                {
                    permissionUsers[id] = row;
                }
                var previous = users.GetValueOrDefault(id);
                users[id] = new PlexDirectoryUser(id,
                    Name(id, row.Attribute("friendlyName")?.Value, row.Attribute("title")?.Value, row.Attribute("username")?.Value, previous?.Name),
                    Email(row.Attribute("email")?.Value) ?? previous?.Email,
                    row.Attribute("restricted")?.Value is "1" or "true" || previous?.IsManaged == true,
                    row.Attribute("thumb")?.Value ?? previous?.Thumb);
            }
        }
        var shares = await ReadXmlAsync(connection, "api/servers/" + Uri.EscapeDataString(serverIdentity) + "/shared_servers", token, ct).ConfigureAwait(false);
        var ids = shares.Descendants().Where(element => element.Name.LocalName == "SharedServer")
            .Select(element => element.Attribute("userID")?.Value).Where(id => !string.IsNullOrWhiteSpace(id)).Cast<string>().ToHashSet(StringComparer.Ordinal);
        foreach (var share in shares.Descendants().Where(element => element.Name.LocalName == "SharedServer"))
        {
            var userId = share.Attribute("userID")?.Value;
            if (userId is not null && users.TryGetValue(userId, out var user))
            {
                users[userId] = user with { LibraryAccess = PlexLibraryAccess.Read(share, permissionUsers.GetValueOrDefault(userId), serverIdentity) };
            }
        }
        foreach (var user in users.Values.Where(user => user.Id != ownerId && !user.IsManaged && !ids.Contains(user.Id)).ToArray())
        {
            // Retaining a friend identity does not retain a revoked share on this owned server.
            users[user.Id] = user with
            {
                LibraryAccess = new AccountLibraryAccess
                {
                    ServerIdentity = serverIdentity,
                    Status = LibraryAccessStatus.Denied,
                    Reason = LibraryAccessReason.NoLibraries
                }
            };
        }
        identity = identity with
        {
            LibraryAccess = new AccountLibraryAccess
            {
                ServerIdentity = serverIdentity,
                Status = LibraryAccessStatus.Verified,
                Reason = LibraryAccessReason.None,
                LibraryIds = ["*"]
            }
        };
        users[ownerId] = identity;
        return new PlexUserDirectory(identity, users, ids);
    }

    private async Task<XDocument> ReadXmlAsync(Connection connection, string path, string token, CancellationToken ct)
    {
        // Plex's established sharing and home-directory endpoints return XML.
        using var request = Request(connection, path, token, "application/xml");
        using var response = await SendAsync(request, ct).ConfigureAwait(false);
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            Async = true,
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 4 * 1024 * 1024
        });
        try
        {
            return await XDocument.LoadAsync(reader, LoadOptions.None, ct).ConfigureAwait(false);
        }
        catch (XmlException exception)
        {
            throw new ReportingException("Plex returned an incompatible user directory.", 502, exception);
        }
    }

    private static HttpRequestMessage Request(Connection connection, string path, string token, string contentType)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, new Uri("https://plex.tv/" + path));
        request.Headers.Accept.ParseAdd(contentType);
        request.Headers.Add("X-Plex-Token", token);
        request.Headers.Add("X-Plex-Client-Identifier", "lensarr-" + connection.Id);
        request.Headers.Add("X-Plex-Product", "Lensarr");
        return request;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        HttpResponseMessage response;
        try
        {
            response = await _client.SendAsync(request, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException exception)
        {
            throw new ReportingException("The Plex account directory could not be reached.", 502, exception);
        }
        catch (OperationCanceledException exception) when (!ct.IsCancellationRequested)
        {
            throw new ReportingException("The Plex account directory timed out.", 504, exception);
        }
        if (response.IsSuccessStatusCode)
        {
            return response;
        }
        var status = response.StatusCode;
        response.Dispose();
        throw new PlatformResponseException(status);
    }

    private static string Name(string id, params string?[] names) => names.FirstOrDefault(name => !string.IsNullOrWhiteSpace(name))?.Trim() ?? "Plex account " + id;
    private static string? Email(string? value) => !string.IsNullOrWhiteSpace(value) && value.Trim().Length <= 254 &&
        MailAddress.TryCreate(value.Trim(), out var address) && address.Address == value.Trim() ? address.Address : null;
}
