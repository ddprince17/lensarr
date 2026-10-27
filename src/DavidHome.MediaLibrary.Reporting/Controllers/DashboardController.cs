using Asp.Versioning;
using DavidHome.MediaLibrary.Reporting.Api;
using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;
using DavidHome.MediaLibrary.Reporting.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.MediaLibrary.Reporting.Controllers;

/// <summary>Dashboard API actions with explicit authorization and injected services.</summary>
/// <param name="store">Transactional application document persistence.</param>
/// <param name="accounts">Identity-backed reviewed media-person linkage.</param>
/// <param name="catalog">Coherent reconciled catalog snapshots.</param>
/// <param name="analytics">Provider-aware playback and person metrics.</param>
/// <param name="cleanup">Evaluates the small administrator cleanup summary using this request's snapshot.</param>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/dashboard")]
public sealed class DashboardController(IReportingStore store, CurrentPersonService accounts, CatalogService catalog, AnalyticsService analytics, CleanupService cleanup) : ReportingControllerBase
{
    private readonly IReportingStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly CurrentPersonService _accounts = accounts ?? throw new ArgumentNullException(nameof(accounts));
    private readonly CatalogService _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
    private readonly AnalyticsService _analytics = analytics ?? throw new ArgumentNullException(nameof(analytics));
    private readonly CleanupService _cleanup = cleanup ?? throw new ArgumentNullException(nameof(cleanup));

    /// <summary>Returns anonymous library totals and entitled personal or administrator metrics.</summary>
    /// <param name="days">Optional reporting window in days; null includes all retained history.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpGet]
    public async Task<IActionResult> DashboardAsync([FromQuery] int? days, CancellationToken ct)
    {
        ApiValidation.Days(days);
        var snapshot = await _catalog.ReadAsync(ct);
        var now = DateTimeOffset.UtcNow;
        var settings = await _store.ReadAsync<AppSettings>("settings", ct) ?? new();
        var analytics = _analytics;
        var metrics = analytics.Titles(snapshot, settings, now, days);
        var people = analytics.People(snapshot, settings, now, days);
        var events = AnalyticsService.SelectEvents(snapshot);
        var watchTime = WatchTimeService.Calculate(snapshot, events, now, days);
        var itemMap = AnalyticsService.ItemTitleMap(snapshot);
        var currentKeys = metrics.Select(x => x.Item.Key).ToHashSet();
        var selected = events.Where(x => days is null || x.StartedAt >= now.AddDays(-days.Value))
            .Where(x => currentKeys.Contains(itemMap.GetValueOrDefault(Identity.For(x.MediaServerConnectionId, x.ExternalItemId)) ?? "")).ToArray();
        var recordedByServer = selected.GroupBy(play => play.MediaServerConnectionId).ToDictionary(group => group.Key,
            group => group.Count(play => play.ActiveSeconds >= settings.MinimumPlaySeconds) + group.Count(play => play.Evidence == EvidenceKind.NativeHistory));
        var sources = WatchTimeService.Sources(snapshot, events, settings, now, days).Select(source => source with
        {
            Name = IsAdministrator ? source.Name : source.Provider.ToString(),
            RecordedPlays = recordedByServer.GetValueOrDefault(source.ConnectionId)
        }).ToArray();
        var communities = IsAdministrator ? (await _store.ReadAllAsync<CommunitySnapshot>(ct))
            .Where(x => snapshot.Connections.Any(c => c.Id == x.ConnectionId && c.Enabled)).ToArray() : [];
        var personId = await _accounts.PersonIdAsync(HttpContext, ct);
        var cleanupSummary = IsAdministrator ? await _cleanup.SummarizeAsync(snapshot, settings, now, ct) : null;
        var timelineDays = Math.Min(days ?? 30, 90);
        var duration = new SessionWatchTimeCalculator(snapshot);
        var timeline = Enumerable.Range(0, timelineDays).Select(i => now.Date.AddDays(i - timelineDays + 1)).Select(date =>
        {
            var daily = selected.Where(x => x.StartedAt.UtcDateTime.Date == date).ToArray();
            var time = duration.Calculate(daily);
            return new
            {
                date = date.ToString("yyyy-MM-dd"),
                plays = daily.Count(x => x.ActiveSeconds >= settings.MinimumPlaySeconds),
                native = daily.Count(x => x.Evidence == EvidenceKind.NativeHistory),
                hours = time.KnownHours ?? 0,
                estimatedHours = time.EstimatedHours ?? 0,
                estimatedPlays = time.EstimatedPlays
            };
        });
        return Ok(new
        {
            movies = metrics.Count(x => x.Item.Kind == MediaKind.Movie),
            series = metrics.Count(x => x.Item.Kind == MediaKind.Series),
            plays = metrics.Sum(x => x.Plays),
            recordedPlays = metrics.Sum(x => x.RecordedPlays),
            nativeHistoryPlays = metrics.Sum(x => x.NativeHistoryPlays),
            watchHours = watchTime.Hours,
            watchTime,
            sources,
            measuredSessions = selected.Count(x => x.ActiveSeconds.HasValue),
            sessions = selected.Length,
            uniqueViewers = metrics.SelectMany(x => x.ViewerIds).Distinct().Count(),
            estimatedBytes = metrics.Where(x => x.Item.SharedAssetsVerified).SelectMany(x => x.Item.Leaves).SelectMany(x => x.Files.Select(f =>
                (key: AssetIdentity.Key(snapshot.Connections.First(c => c.Id == x.ConnectionId), f, out _), f.SizeBytes)))
                .GroupBy(x => x.key).Sum(x => x.Max(v => v.SizeBytes ?? 0)),
            topTitles = metrics.OrderByDescending(x => x.RecordedPlays).ThenByDescending(x => x.ProviderPlayCount).Take(6).Select(x => ApiResponseMapping.TitleDto(x, IsAdministrator)),
            topPeople = IsAdministrator ? people.OrderByDescending(x => x.WatchHours).ThenByDescending(x => x.RecordedPlays)
                .ThenByDescending(x => x.ProviderPlayCount).Take(5).Select(x => ApiResponseMapping.PersonDto(x, snapshot)).ToArray() : [],
            personal = personId is null ? null : people.Where(x => x.Person.Id == personId).Select(x => ApiResponseMapping.PersonDto(x, snapshot)).FirstOrDefault(),
            timeline,
            communities,
            cleanupSummary,
            unmatchedAccounts = IsAdministrator ? snapshot.Users.Count(x => snapshot.Connections.Any(c => c.Id == x.ConnectionId && c.Kind is ProviderKind.Wizarr or ProviderKind.Seerr or ProviderKind.Tautulli) &&
                snapshot.Users.Count(u => u.PersonId == x.PersonId) == 1) : 0,
            minimumPlaySeconds = settings.MinimumPlaySeconds,
            warnings = snapshot.Connections.Where(x => x.Enabled && x.Error is not null).Select(x => x.Name + " needs attention").ToArray()
        });
    }
}
