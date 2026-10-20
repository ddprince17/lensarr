using Asp.Versioning;
using DavidHome.MediaLibrary.Reporting.Api;
using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.MediaLibrary.Reporting.Controllers;

/// <summary>Library API actions with explicit authorization and injected services.</summary>
/// <param name="store">Transactional application document persistence.</param>
/// <param name="catalog">Coherent reconciled catalog snapshots.</param>
/// <param name="analytics">Provider-aware playback and person metrics.</param>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/library")]
public sealed class LibraryController(IReportingStore store, CatalogService catalog, AnalyticsService analytics) : ReportingControllerBase
{
    private readonly IReportingStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly CatalogService _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
    private readonly AnalyticsService _analytics = analytics ?? throw new ArgumentNullException(nameof(analytics));

    /// <summary>Returns a filtered, paged library with administrator-only metadata redacted for viewers.</summary>
    /// <param name="search">Optional title text to match without regard to case.</param>
    /// <param name="kind">Optional movie or series filter.</param>
    /// <param name="sort">The requested popularity, activity, size, date or title ordering.</param>
    /// <param name="days">Optional reporting window in days; null includes all retained history.</param>
    /// <param name="page">The requested page, normalized to at least one.</param>
    /// <param name="pageSize">The page size, restricted to between one and 100.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpGet]
    public async Task<IActionResult> LibraryAsync([FromQuery] string? search, [FromQuery] string? kind, [FromQuery] string? sort, [FromQuery] int? days, [FromQuery] int page = 1, [FromQuery] int pageSize = 25, CancellationToken ct = default)
    {
        ApiValidation.Days(days);
        var snapshot = await _catalog.ReadAsync(ct);
        var settings = await _store.ReadAsync<AppSettings>("settings", ct) ?? new();
        var metrics = _analytics.Titles(snapshot, settings, DateTimeOffset.UtcNow, days);
        foreach (var metric in metrics)
        {
            metric.ProtectionReasons = ProtectionService.Reasons(metric.Item, snapshot.Protections, DateTimeOffset.UtcNow);
        }
        var filtered = metrics.Where(x => string.IsNullOrWhiteSpace(search) || x.Item.Title.Contains(search, StringComparison.OrdinalIgnoreCase))
            .Where(x => string.IsNullOrWhiteSpace(kind) || x.Item.Kind.ToString().Equals(kind, StringComparison.OrdinalIgnoreCase));
        filtered = sort switch
        {
            "least" => filtered.OrderBy(x => x.RecordedPlays).ThenBy(x => x.ProviderPlayCount),
            "lastPlayed" => filtered.OrderBy(x => x.LastPlayedAt),
            "size" => filtered.OrderByDescending(x => x.Item.EstimatedBytes),
            "added" => filtered.OrderByDescending(x => x.Item.FirstAvailableAt),
            "title" => filtered.OrderBy(x => x.Item.Title),
            _ => filtered.OrderByDescending(x => x.RecordedPlays).ThenByDescending(x => x.ProviderPlayCount)
        };
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var all = filtered.ToArray();
        return Ok(new { items = all.Skip((page - 1) * pageSize).Take(pageSize).Select(x => ApiResponseMapping.TitleDto(x, IsAdministrator)), total = all.Length, page, pageSize });
    }

    /// <summary>Returns named title-viewer metrics for administrators.</summary>
    /// <param name="key">The canonical catalog title key.</param>
    /// <param name="days">Optional reporting window in days; null includes all retained history.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpGet("{key}/watchers")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> WatchersAsync([FromRoute] string key, [FromQuery] int? days, CancellationToken ct)
    {
        ApiValidation.Days(days);
        var snapshot = await _catalog.ReadAsync(ct);
        var settings = await _store.ReadAsync<AppSettings>("settings", ct) ?? new();
        if (!snapshot.Titles.Any(x => x.Key == key))
        {
            throw new ReportingException("Title not found.", 404);
        }
        var viewers = snapshot.People.Where(x => x.MergedIntoId is null).Select(person =>
        {
            var metric = _analytics.Titles(snapshot, settings, DateTimeOffset.UtcNow, days, person.Id).Single(x => x.Item.Key == key);
            var accounts = snapshot.Users.Where(user => user.PersonId == person.Id).ToArray();
            var name = !string.IsNullOrWhiteSpace(person.Name) ? person.Name :
                accounts.FirstOrDefault(user => !string.IsNullOrWhiteSpace(user.Name))?.Name ??
                (accounts.FirstOrDefault() is { } account ? "Account " + account.ExternalId : "Unidentified account");
            return new { person.Id, Name = name, metric.Plays, metric.RecordedPlays, metric.NativeHistoryPlays, metric.ProviderPlayCount, metric.WatchHours, metric.WatchTime, metric.LastPlayedAt };
        }).Where(x => x.Plays > 0 || x.NativeHistoryPlays > 0 || x.ProviderPlayCount > 0 || x.LastPlayedAt.HasValue);
        return Ok(viewers.OrderByDescending(x => x.RecordedPlays).ThenByDescending(x => x.ProviderPlayCount));
    }
}
