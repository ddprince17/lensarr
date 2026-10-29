using Asp.Versioning;
using DavidHome.Lensarr.Api;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Security;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.Lensarr.Controllers;

/// <summary>Dashboard API actions with explicit authorization and injected services.</summary>
/// <param name="queries">Indexed overview aggregates and bounded reporting details.</param>
/// <param name="accounts">Identity-backed reviewed media-person linkage.</param>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/dashboard")]
public sealed class DashboardController(IReportingQueries queries, CurrentPersonService accounts) : ReportingControllerBase
{
    private readonly IReportingQueries _queries = queries ?? throw new ArgumentNullException(nameof(queries));
    private readonly CurrentPersonService _accounts = accounts ?? throw new ArgumentNullException(nameof(accounts));

    /// <summary>Returns anonymous library totals and entitled personal or administrator metrics.</summary>
    /// <param name="days">Optional reporting window in days; null includes all retained history.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpGet]
    public async Task<IActionResult> DashboardAsync([FromQuery] int? days, CancellationToken ct)
    {
        ApiValidation.Days(days);
        var personId = await _accounts.PersonIdAsync(HttpContext, ct);
        var metrics = await _queries.DashboardAsync(days, personId, IsAdministrator, ct);
        return Ok(new
        {
            metrics.Movies,
            metrics.Series,
            metrics.Plays,
            recordedPlays = metrics.Plays + metrics.NativeHistoryPlays,
            metrics.NativeHistoryPlays,
            watchHours = metrics.WatchTime.Hours,
            metrics.WatchTime,
            sources = metrics.Sources.Select(source => source with { Name = IsAdministrator ? source.Name : source.Provider.ToString() }),
            metrics.MeasuredSessions,
            metrics.Sessions,
            metrics.UniqueViewers,
            metrics.EstimatedBytes,
            topTitles = metrics.TopTitles.Select(title => ApiResponseMapping.TitleDto(title, IsAdministrator)),
            topPeople = metrics.TopPeople.Select(person => ApiResponseMapping.PersonDto(person, metrics.Connections)),
            personal = metrics.Personal is null ? null : ApiResponseMapping.PersonDto(metrics.Personal, metrics.Connections),
            metrics.Timeline,
            metrics.CleanupSummary,
            metrics.UnmatchedAccounts,
            metrics.MinimumPlaySeconds,
            metrics.Warnings
        });
    }
}
