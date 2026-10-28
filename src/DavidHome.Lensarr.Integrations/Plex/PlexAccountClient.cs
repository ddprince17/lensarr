using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Integrations.Plex;

/// <summary>Factory-managed typed client for Plex's strong PIN authorization and server discovery APIs.</summary>
/// <param name="client">The injected client configured for the fixed Plex account API.</param>
public sealed class PlexAccountClient(HttpClient client)
{
    /// <summary>The product identity shared by Plex API requests and the hosted authorization context.</summary>
    public const string ProductName = "Lensarr";

    private readonly HttpClient _client = client ?? throw new ArgumentNullException(nameof(client));
    private static readonly JsonSerializerOptions ResponseOptions = new(JsonSerializerDefaults.Web) { RespectNullableAnnotations = true };

    /// <summary>Creates a strong PIN that can be authorized in Plex's own sign-in page.</summary>
    /// <param name="clientIdentifier">The stable identifier of the connection being configured.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>The temporary authorization challenge.</returns>
    public async Task<PlexPin> CreatePinAsync(string clientIdentifier, CancellationToken ct)
    {
        using var request = Request(HttpMethod.Post, "pins", clientIdentifier);
        request.Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["strong"] = "true" });
        return await ReadAsync<PlexPin>(request, ct).ConfigureAwait(false);
    }

    /// <summary>Checks whether the administrator has authorized an existing challenge.</summary>
    /// <param name="clientIdentifier">The identifier used to create the challenge.</param>
    /// <param name="pinId">The temporary Plex challenge identifier.</param>
    /// <param name="code">The strong challenge code supplied by Plex.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>The challenge with an account token only after authorization.</returns>
    public async Task<PlexPin> CheckPinAsync(string clientIdentifier, long pinId, string code, CancellationToken ct)
    {
        using var request = Request(HttpMethod.Get, $"pins/{pinId.ToString(CultureInfo.InvariantCulture)}?code={Uri.EscapeDataString(code)}", clientIdentifier);
        return await ReadAsync<PlexPin>(request, ct).ConfigureAwait(false);
    }

    /// <summary>Lists servers available to the authorized account, including resource-specific credentials.</summary>
    /// <param name="clientIdentifier">The identifier used to authorize the account.</param>
    /// <param name="accountToken">The temporary authorized account credential.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>The upstream resources; callers must filter ownership before exposing server choices.</returns>
    public async Task<PlexResource[]> GetResourcesAsync(string clientIdentifier, string accountToken, CancellationToken ct)
    {
        using var request = Request(HttpMethod.Get, "resources?includeHttps=1&includeRelay=1&includeIPv6=1", clientIdentifier);
        request.Headers.Add("X-Plex-Token", accountToken);
        return await ReadAsync<PlexResource[]>(request, ct).ConfigureAwait(false);
    }

    private static HttpRequestMessage Request(HttpMethod method, string path, string clientIdentifier)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Add("X-Plex-Client-Identifier", clientIdentifier);
        request.Headers.Add("X-Plex-Product", ProductName);
        return request;
    }

    private async Task<T> ReadAsync<T>(HttpRequestMessage request, CancellationToken ct)
    {
        using var response = await SendAsync(request, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new ReportingException("Plex account authorization failed. Start sign-in again or use a manual connection.", 502);
        }
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(ResponseOptions, ct).ConfigureAwait(false) ??
                throw new ReportingException("Plex returned an empty account response.", 502);
        }
        catch (JsonException exception)
        {
            throw new ReportingException("Plex returned an incompatible account response.", 502, exception);
        }
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        try
        {
            return await _client.SendAsync(request, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException exception)
        {
            throw new ReportingException("The Plex account service could not be reached. Try again or use a manual connection.", 502, exception);
        }
        catch (OperationCanceledException exception) when (!ct.IsCancellationRequested)
        {
            throw new ReportingException("The Plex account service timed out. Try again.", 504, exception);
        }
    }
}
