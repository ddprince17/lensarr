using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Integrations.Jellyfin;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Integrations;

/// <summary>Bounded provider HTTP requests with header authentication, timeouts and safe errors.</summary>
/// <param name="client">The injected typed HTTP client with credential-safe handlers.</param>
/// <param name="secrets">Persistent application secret protection.</param>
public sealed class PlatformHttp(HttpClient client, ISecretProtector secrets)
{
    private readonly HttpClient _client = client ?? throw new ArgumentNullException(nameof(client));
    private readonly ISecretProtector _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
    private static readonly JsonSerializerOptions ResponseOptions = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    /// <summary>Reads bounded provider JSON with a timeout covering both headers and response content.</summary>
    /// <param name="connection">The configured source connection with its upstream identity and credentials.</param>
    /// <param name="path">The provider-relative request route.</param>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <param name="start">Optional Plex pagination offset.</param>
    /// <param name="size">The requested Plex page size, required when an offset is supplied.</param>
    /// <returns>A JSON document owned by the caller, which must be disposed after parsing.</returns>
    public Task<JsonDocument> GetAsync(Connection connection, string path, CancellationToken ct,
        int? start = null, int? size = null) => GetAsync<JsonDocument>(connection, path, ct, start, size);

    /// <summary>Deserializes a bounded provider response into its declared API model.</summary>
    /// <typeparam name="TResponse">The response model, whose required members must be present.</typeparam>
    /// <param name="connection">The configured source connection with its upstream identity and credentials.</param>
    /// <param name="path">The provider-relative request route.</param>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <param name="start">Optional Plex pagination offset.</param>
    /// <param name="size">The requested Plex page size, required when an offset is supplied.</param>
    /// <returns>The deserialized response; null or incompatible payloads produce a safe provider error.</returns>
    public async Task<TResponse> GetAsync<TResponse>(Connection connection, string path, CancellationToken ct,
        int? start = null, int? size = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        ct = timeout.Token;
        using var request = Request(connection, HttpMethod.Get, path);
        if (start is not null)
        {
            request.Headers.Add("X-Plex-Container-Start", start.Value.ToString(CultureInfo.InvariantCulture));
            request.Headers.Add("X-Plex-Container-Size", size!.Value.ToString(CultureInfo.InvariantCulture));
        }
        using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        Check(response);
        if (response.Content.Headers.ContentLength > 64 * 1024 * 1024)
        {
            throw new ReportingException("The provider response exceeds the supported size.", 502);
        }
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var block = new byte[65536];
        int read;
        while ((read = await stream.ReadAsync(block, ct).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > 64 * 1024 * 1024)
            {
                throw new ReportingException("The provider response exceeds the supported size.", 502);
            }
            await buffer.WriteAsync(block.AsMemory(0, read), ct).ConfigureAwait(false);
        }
        buffer.Position = 0;
        using var content = new StreamContent(buffer);
        content.Headers.ContentType = response.Content.Headers.ContentType;
        try
        {
            return await content.ReadFromJsonAsync<TResponse>(ResponseOptions, ct).ConfigureAwait(false) ??
                throw new ReportingException("The provider returned an empty JSON response.", 502);
        }
        catch (JsonException exception)
        {
            throw new ReportingException("The provider returned an invalid or incompatible JSON response.", 502, exception);
        }
    }

    /// <summary>Sends one bounded provider API mutation and rejects unsuccessful HTTP statuses.</summary>
    /// <param name="connection">The configured source connection with its upstream identity and credentials.</param>
    /// <param name="method">The provider HTTP method.</param>
    /// <param name="path">The provider-relative request route.</param>
    /// <param name="body">Optional JSON content submitted to the configured provider.</param>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>A task that completes when the operation finishes.</returns>
    public async Task SendAsync(Connection connection, HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var request = Request(connection, method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: ModelJson.Options);
        }
        using var response = await _client.SendAsync(request, ct).ConfigureAwait(false);
        Check(response);
    }

    private HttpRequestMessage Request(Connection connection, HttpMethod method, string path)
    {
        var secret = _secrets.Unprotect(connection.SecretCiphertext);
        if (connection.Kind == ProviderKind.Tautulli && connection.LegacyQueryApiKey)
        {
            path += (path.Contains('?') ? "&" : "?") + "apikey=" + Uri.EscapeDataString(secret);
        }
        var request = new HttpRequestMessage(method, new Uri(new Uri(connection.BaseUrl.TrimEnd('/') + "/"), path.TrimStart('/')));
        request.Headers.Accept.ParseAdd("application/json");
        switch (connection.Kind)
        {
            case ProviderKind.Plex:
                request.Headers.Add("X-Plex-Token", secret);
                request.Headers.Add("X-Plex-Client-Identifier", "media-library-reporting-" + connection.Id);
                request.Headers.Add("X-Plex-Product", "Media Library Reporting");
                break;
            case ProviderKind.Jellyfin:
                request.Headers.Authorization = JellyfinAuthorization.Create(secret);
                break;
            default:
                request.Headers.Add("X-Api-Key", secret);
                break;
        }
        return request;
    }

    private static void Check(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
        {
            throw new PlatformResponseException(response.StatusCode);
        }
    }
}
