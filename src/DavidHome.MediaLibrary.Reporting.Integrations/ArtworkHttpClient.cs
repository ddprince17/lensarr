using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Integrations.Jellyfin;
using DavidHome.MediaLibrary.Reporting.Models;
using Microsoft.Extensions.Logging;

namespace DavidHome.MediaLibrary.Reporting.Integrations;

/// <summary>A factory-managed image client with persistent HTTP validators and bounded raster downloads.</summary>
/// <param name="http">The typed HTTP client, configured without automatic redirects or cookies.</param>
/// <param name="secrets">Protected provider credentials, sent only to the configured provider origin.</param>
/// <param name="files">Persistent image bytes and validation metadata.</param>
/// <param name="logger">Reports optional provider failures with their exception details.</param>
/// <param name="diagnostics">Removes provider credentials before logging.</param>
public sealed class ArtworkHttpClient(HttpClient http, ISecretProtector secrets, IArtworkFiles files,
    ILogger<ArtworkHttpClient> logger, IExceptionDiagnostics diagnostics) : IArtworkCache
{
    private readonly ILogger<ArtworkHttpClient> _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    private readonly IExceptionDiagnostics _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
    private readonly HttpClient _http = http ?? throw new ArgumentNullException(nameof(http));
    private readonly ISecretProtector _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
    private readonly IArtworkFiles _files = files ?? throw new ArgumentNullException(nameof(files));
    private const int MaximumBytes = 8 * 1024 * 1024;

    /// <inheritdoc />
    public async Task<(CachedImage? Image, bool Downloaded, string? Warning)> UpdateAsync(string key, Connection connection, ArtworkReference reference, CancellationToken ct)
    {
        var cached = await _files.ReadAsync(key, ct).ConfigureAwait(false);
        var location = Resolve(connection, reference.Url);
        var sameLocation = cached?.Url == location.AbsoluteUri;
        var sameRevision = cached?.Revision == reference.Revision;
        if (cached is not null && sameLocation && sameRevision &&
            (reference.Revision is not null || cached.EntityTag is null && cached.LastModified is null))
        {
            return (cached.Image, false, null);
        }
        // Only the optional provider operation is recoverable; storage failures and caller cancellation propagate.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            return await RefreshAsync(key, connection, reference, location, sameLocation ? cached : null, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is HttpRequestException or ProviderHttpException or ReportingException ||
            error is OperationCanceledException && !ct.IsCancellationRequested)
        {
            _logger.LogWarning(_diagnostics.Sanitize(error, connection), "Artwork {ArtworkKey} could not be refreshed for connection {ConnectionId}; cached artwork is retained.", key, connection.Id);
            return (cached?.Image, false, "Some artwork could not be refreshed; cached images and initials remain available.");
        }
    }

    private async Task<(CachedImage? Image, bool Downloaded, string? Warning)> RefreshAsync(string key, Connection connection,
        ArtworkReference reference, Uri location, ArtworkCacheEntry? cached, CancellationToken ct)
    {
        var changed = cached?.Revision != reference.Revision;
        if (cached is not null)
        {
            using var head = await SendAsync(connection, HttpMethod.Head, location, cached, ct).ConfigureAwait(false);
            if (head.StatusCode == HttpStatusCode.NotModified || head.IsSuccessStatusCode &&
                (Unchanged(head, cached) == true || Unchanged(head, cached) is null && reference.Revision == cached.Revision))
            {
                return await ReuseAsync(cached, reference.Revision, ct).ConfigureAwait(false);
            }
            if (!head.IsSuccessStatusCode && head.StatusCode is not (HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented))
            {
                throw new PlatformResponseException(head.StatusCode);
            }
            changed |= Unchanged(head, cached) == false;
        }
        using var response = await SendAsync(connection, HttpMethod.Get, location, cached, ct).ConfigureAwait(false);
        if (cached is not null && (response.StatusCode == HttpStatusCode.NotModified ||
            response.IsSuccessStatusCode && (Unchanged(response, cached) == true || Unchanged(response, cached) is null && !changed)))
        {
            return await ReuseAsync(cached, reference.Revision, ct).ConfigureAwait(false);
        }
        if (!response.IsSuccessStatusCode)
        {
            throw new PlatformResponseException(response.StatusCode);
        }

        if (response.Content.Headers.ContentLength > MaximumBytes)
        {
            throw new ReportingException("Artwork exceeds the supported image size.");
        }

        await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var output = new MemoryStream();
        var block = new byte[65536];
        int read;
        while ((read = await input.ReadAsync(block, ct).ConfigureAwait(false)) > 0)
        {
            if (output.Length + read > MaximumBytes)
            {
                throw new ReportingException("Artwork exceeds the supported image size.");
            }

            await output.WriteAsync(block.AsMemory(0, read), ct).ConfigureAwait(false);
        }
        var bytes = output.ToArray();
        var type = ContentType(bytes) ?? throw new ReportingException("The provider did not return a supported raster image.");
        var image = new CachedImage(key, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        await _files.SaveAsync(new ArtworkCacheEntry
        {
            Image = image,
            Url = location.AbsoluteUri,
            Revision = reference.Revision,
            EntityTag = response.Headers.ETag?.ToString(),
            LastModified = response.Content.Headers.LastModified,
            ContentType = type,
            DownloadedAt = DateTimeOffset.UtcNow
        }, bytes, ct).ConfigureAwait(false);
        return (image, true, null);
    }

    private async Task<(CachedImage? Image, bool Downloaded, string? Warning)> ReuseAsync(ArtworkCacheEntry cached, string? revision, CancellationToken ct)
    {
        if (revision != cached.Revision)
        {
            await _files.SaveAsync(cached with
            {
                Revision = revision
            }, null, ct).ConfigureAwait(false);
        }

        return (cached.Image, false, null);
    }

    private async Task<HttpResponseMessage> SendAsync(Connection connection, HttpMethod method, Uri location, ArtworkCacheEntry? cached, CancellationToken ct)
    {
        var origin = new Uri(connection.BaseUrl.TrimEnd('/') + "/");
        for (var redirects = 0; redirects <= 3; redirects++)
        {
            if (location.Scheme is not ("http" or "https") || location.UserInfo.Length > 0)
            {
                throw new ReportingException("Unsupported artwork redirect location.");
            }

            var authenticated = origin.Scheme == location.Scheme && origin.Authority == location.Authority;
            if (!authenticated && !PublicImageLocation(location))
            {
                throw new ReportingException("Unsupported external artwork location.");
            }

            using var request = new HttpRequestMessage(method, location);
            request.Headers.Accept.ParseAdd("image/avif,image/webp,image/png,image/jpeg,image/gif");
            if (authenticated)
            {
                var secret = _secrets.Unprotect(connection.SecretCiphertext);
                if (connection.Kind == ProviderKind.Jellyfin)
                {
                    request.Headers.Authorization = JellyfinAuthorization.Create(secret);
                }
                else
                {
                    var header = connection.Kind == ProviderKind.Plex ? "X-Plex-Token" : "X-Api-Key";
                    request.Headers.TryAddWithoutValidation(header, secret);
                }
            }
            if (cached?.EntityTag is string tag && EntityTagHeaderValue.TryParse(tag, out var entityTag))
            {
                request.Headers.IfNoneMatch.Add(entityTag);
            }

            if (cached?.LastModified is DateTimeOffset modified)
            {
                request.Headers.IfModifiedSince = modified;
            }

            var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if ((int)response.StatusCode is >= 300 and <= 399 && response.StatusCode != HttpStatusCode.NotModified && response.Headers.Location is Uri next)
            {
                location = new Uri(location, next);
                response.Dispose();
                continue;
            }
            return response;
        }
        throw new ReportingException("The artwork provider redirected too many times.");
    }

    private static Uri Resolve(Connection connection, string value)
    {
        var reference = ArtworkReference.From(value) ?? throw new ReportingException("Invalid artwork location.");
        var origin = new Uri(connection.BaseUrl.TrimEnd('/') + "/");
        var valueWithoutRoot = reference.Url.StartsWith('/') ? reference.Url.TrimStart('/') : reference.Url;
        if (!Uri.TryCreate(origin, valueWithoutRoot, out var uri) || uri.Scheme is not ("http" or "https") || uri.UserInfo.Length > 0)
        {
            throw new ReportingException("Invalid artwork location.");
        }

        return uri;
    }

    private static bool PublicImageLocation(Uri uri) => uri.Scheme == "https" && uri.UserInfo.Length == 0 &&
        uri.HostNameType == UriHostNameType.Dns && !uri.IsLoopback && !uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase);

    private static bool? Unchanged(HttpResponseMessage response, ArtworkCacheEntry cached)
    {
        if (response.Headers.ETag is { } tag && cached.EntityTag is not null)
        {
            return tag.ToString() == cached.EntityTag;
        }

        if (response.Content.Headers.LastModified is DateTimeOffset date && cached.LastModified is DateTimeOffset previous)
        {
            return date == previous;
        }

        return null;
    }

    private static string? ContentType(byte[] bytes)
    {
        var data = bytes.AsSpan();
        if (data.StartsWith(new byte[] { 0xff, 0xd8, 0xff }))
        {
            return "image/jpeg";
        }

        if (data.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
        {
            return "image/png";
        }

        if (data.StartsWith("GIF87a"u8) || data.StartsWith("GIF89a"u8))
        {
            return "image/gif";
        }

        if (data.Length >= 12 && data[..4].SequenceEqual("RIFF"u8) && data[8..12].SequenceEqual("WEBP"u8))
        {
            return "image/webp";
        }

        if (data.Length >= 12 && data[4..8].SequenceEqual("ftyp"u8) && (data[8..12].SequenceEqual("avif"u8) || data[8..12].SequenceEqual("avis"u8)))
        {
            return "image/avif";
        }

        return null;
    }
}
