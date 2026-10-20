using Asp.Versioning;
using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;

namespace DavidHome.MediaLibrary.Reporting.Controllers;

/// <summary>Serves authorized cached images without requesting remote provider content.</summary>
/// <param name="catalog">Available titles and provider identities.</param>
/// <param name="accounts">The caller's reviewed person association.</param>
/// <param name="files">Persistent, validated local image files.</param>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/artwork")]
public sealed class ArtworkController(CatalogService catalog, AccountService accounts, IArtworkFiles files) : ReportingControllerBase
{
    private readonly CatalogService _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
    private readonly AccountService _accounts = accounts ?? throw new ArgumentNullException(nameof(accounts));
    private readonly IArtworkFiles _files = files ?? throw new ArgumentNullException(nameof(files));

    /// <summary>Returns a locally cached poster or an avatar visible to the current caller.</summary>
    /// <param name="key">The stable opaque cache key.</param>
    /// <param name="ct">Cancellation requested by the caller.</param>
    /// <returns>A conditional image result or not found when unavailable or outside the caller's access.</returns>
    [HttpGet("{key:length(64)}")]
    [HttpHead("{key:length(64)}")]
    public async Task<IActionResult> ImageAsync([FromRoute] string key, CancellationToken ct)
    {
        var snapshot = await _catalog.ReadAsync(ct);
        var allowed = snapshot.Titles.SelectMany(title => title.Sources).Any(item => item.PosterImage?.Key == key);
        if (!allowed)
        {
            var personId = await _accounts.PersonIdAsync(HttpContext, ct);
            var people = snapshot.People.ToDictionary(person => person.Id);
            var enabled = snapshot.Connections.Where(connection => connection.Enabled).Select(connection => connection.Id).ToHashSet();
            allowed = snapshot.Users.Any(user => enabled.Contains(user.ConnectionId) && user.AvatarImage?.Key == key &&
                (IsAdministrator || Identity.PersonId(user.PersonId, people) == personId));
        }
        if (!allowed) return NotFound();
        var image = await _files.OpenAsync(key, ct);
        if (image is null) return NotFound();
        Response.Headers.CacheControl = "private, max-age=86400";
        return File(image.Value.Content, image.Value.Entry.ContentType, image.Value.Entry.DownloadedAt,
            new EntityTagHeaderValue('"' + image.Value.Entry.Image.Hash + '"'));
    }
}
