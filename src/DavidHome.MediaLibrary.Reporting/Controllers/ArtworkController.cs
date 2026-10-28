using Asp.Versioning;
using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;

namespace DavidHome.MediaLibrary.Reporting.Controllers;

/// <summary>Serves authorized cached images without requesting remote provider content.</summary>
/// <param name="queries">Indexed image ownership and canonical account links.</param>
/// <param name="accounts">The caller's reviewed person association.</param>
/// <param name="files">Persistent, validated local image files.</param>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/artwork")]
public sealed class ArtworkController(IReportingQueries queries, CurrentPersonService accounts, IArtworkFiles files) : ReportingControllerBase
{
    private const int CacheSeconds = 86400;
    private readonly CurrentPersonService _accounts = accounts ?? throw new ArgumentNullException(nameof(accounts));
    private readonly IArtworkFiles _files = files ?? throw new ArgumentNullException(nameof(files));

    /// <summary>Returns a locally cached poster or an avatar visible to the current caller.</summary>
    /// <param name="key">The stable opaque cache key.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>A conditional image result or not found when unavailable or outside the caller's access.</returns>
    [HttpGet("{key:length(64)}")]
    [HttpHead("{key:length(64)}")]
    [ResponseCache(Duration = CacheSeconds, Location = ResponseCacheLocation.Client)]
    public async Task<IActionResult> ImageAsync([FromRoute] string key, CancellationToken ct)
    {
        var personId = IsAdministrator ? null : await _accounts.PersonIdAsync(HttpContext, ct);
        var allowed = await queries.CanReadArtworkAsync(key, personId, IsAdministrator, ct);
        if (!allowed)
        {
            return NotFound();
        }

        var image = await _files.OpenAsync(key, ct);
        if (image is null)
        {
            return NotFound();
        }

        Response.Headers.CacheControl = $"private, max-age={CacheSeconds}";
        return File(image.Value.Content, image.Value.Entry.ContentType, image.Value.Entry.DownloadedAt,
            new EntityTagHeaderValue('"' + image.Value.Entry.Image.Hash + '"'));
    }
}
