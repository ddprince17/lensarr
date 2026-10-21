using Asp.Versioning;
using DavidHome.MediaLibrary.Reporting.Api;
using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;
using DavidHome.MediaLibrary.Reporting.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.MediaLibrary.Reporting.Controllers;

/// <summary>People API actions with explicit authorization and injected services.</summary>
/// <param name="gate">The shared gate serializing operations that affect deletion decisions.</param>
/// <param name="store">Transactional application document persistence.</param>
/// <param name="accounts">Local authentication and reviewed person linkage.</param>
/// <param name="catalog">Coherent reconciled catalog snapshots.</param>
/// <param name="analytics">Provider-aware playback and person metrics.</param>
/// <param name="cleanup">Reviewed cleanup workflows and audit operations.</param>
/// <param name="activity">Paged person history and reconciled source explanations.</param>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/people")]
public sealed class PeopleController(
    OperationGate gate,
    IReportingStore store,
    AccountService accounts,
    CatalogService catalog,
    AnalyticsService analytics,
    CleanupService cleanup,
    PersonActivityService activity) : ReportingControllerBase
{
    private readonly OperationGate _gate = gate ?? throw new ArgumentNullException(nameof(gate));
    private readonly IReportingStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly AccountService _accounts = accounts ?? throw new ArgumentNullException(nameof(accounts));
    private readonly CatalogService _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
    private readonly AnalyticsService _analytics = analytics ?? throw new ArgumentNullException(nameof(analytics));
    private readonly CleanupService _cleanup = cleanup ?? throw new ArgumentNullException(nameof(cleanup));
    private readonly PersonActivityService _activity = activity ?? throw new ArgumentNullException(nameof(activity));

    /// <summary>Returns reviewed people and viewing metrics within the caller's access.</summary>
    /// <param name="days">Optional reporting window in days; null includes all retained history.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpGet]
    public async Task<IActionResult> PeopleAsync([FromQuery] int? days, CancellationToken ct)
    {
        ApiValidation.Days(days);
        var snapshot = await _catalog.ReadAsync(ct);
        var settings = await _store.ReadAsync<AppSettings>("settings", ct) ?? new();
        var personId = await _accounts.PersonIdAsync(HttpContext, ct);
        return Ok(_analytics.People(snapshot, settings, DateTimeOffset.UtcNow, days)
            .Where(x => IsAdministrator || x.Person.Id == personId).Select(x => ApiResponseMapping.PersonDto(x, snapshot)));
    }

    /// <summary>Searches, filters and sorts authorized people before selecting one page.</summary>
    /// <param name="query">The validated directory filters and pagination controls.</param>
    /// <param name="ct">Cancellation requested by the client or host shutdown.</param>
    /// <returns>One page, matching counts and authorized platform choices.</returns>
    [HttpGet("browse")]
    public async Task<IActionResult> BrowseAsync([FromQuery] PeopleBrowseQuery query, CancellationToken ct)
    {
        ApiValidation.Days(query.Days);
        if (query.Sort is not ("hours" or "plays" or "name" or "recent") ||
            query.Activity is not ("all" or "active" or "inactive") ||
            query.Platform is { } platform && !Enum.IsDefined(platform))
        {
            throw new ReportingException("Choose a valid people sort, activity filter and platform.");
        }
        var snapshot = await _catalog.ReadAsync(ct);
        var settings = await _store.ReadAsync<AppSettings>("settings", ct) ?? new();
        var personId = await _accounts.PersonIdAsync(HttpContext, ct);
        var people = _analytics.People(snapshot, settings, DateTimeOffset.UtcNow, query.Days)
            .Where(person => IsAdministrator || person.Person.Id == personId).ToArray();
        var connections = snapshot.Connections.ToDictionary(connection => connection.Id);
        bool HasPlatform(PersonMetrics person, ProviderKind kind) => person.Accounts.Any(account =>
            connections.TryGetValue(account.ConnectionId, out var connection) && connection.Kind == kind);
        var search = query.Search?.Trim();
        bool Contains(string? value) => value?.Contains(search!, StringComparison.OrdinalIgnoreCase) == true;
        bool HasActivity(PersonMetrics person) => person.RecordedPlays > 0 || person.UniqueTitles > 0 || person.WatchHours > 0;
        var filtered = people.Where(person => string.IsNullOrEmpty(search) || Contains(person.Person.Name) || Contains(person.Person.Email) ||
                person.Accounts.Any(account => Contains(account.Name) || Contains(account.Email)))
            .Where(person => query.Platform is null || HasPlatform(person, query.Platform.Value))
            .Where(person => query.Activity == "all" || HasActivity(person) == (query.Activity == "active"));
        var ordered = query.Sort switch
        {
            "plays" => filtered.OrderByDescending(person => person.RecordedPlays).ThenByDescending(person => person.ProviderPlayCount),
            "name" => filtered.OrderBy(person => person.Person.Name, StringComparer.OrdinalIgnoreCase),
            "recent" => filtered.OrderByDescending(person => person.LastPlayedAt),
            _ => filtered.OrderByDescending(person => person.WatchHours).ThenByDescending(person => person.RecordedPlays).ThenByDescending(person => person.ProviderPlayCount)
        };
        var all = ordered.ThenBy(person => person.Person.Id, StringComparer.Ordinal).ToArray();
        var pageSize = Math.Clamp(query.PageSize, 1, 100);
        var page = Math.Clamp(query.Page, 1, Math.Max(1, (all.Length - 1) / pageSize + 1));
        return Ok(new
        {
            items = all.Skip((page - 1) * pageSize).Take(pageSize).Select(person => ApiResponseMapping.PersonDto(person, snapshot)).ToArray(),
            total = all.Length,
            totalPeople = people.Length,
            page,
            pageSize,
            platforms = people.SelectMany(person => person.Accounts).Select(account => connections.GetValueOrDefault(account.ConnectionId)?.Kind)
                .OfType<ProviderKind>().Distinct().Order().ToArray()
        });
    }

    /// <summary>Returns the requested person's selected playback and source details within the caller's access.</summary>
    /// <param name="id">The canonical person identifier.</param>
    /// <param name="days">The reporting window; null includes all retained history.</param>
    /// <param name="page">The requested one-based activity page.</param>
    /// <param name="pageSize">The number of playback records per page, up to 100.</param>
    /// <param name="ct">Cancellation requested by the client or host shutdown.</param>
    /// <returns>The authorized person, a history page and reconciled source explanations.</returns>
    [HttpGet("{id}/activity")]
    public async Task<IActionResult> ActivityAsync([FromRoute] string id, [FromQuery] int? days,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        ApiValidation.Days(days);
        if (!IsAdministrator && await _accounts.PersonIdAsync(HttpContext, ct) != id)
        {
            throw new ReportingException("Person not found.", 404);
        }
        var snapshot = await _catalog.ReadAsync(ct);
        var settings = await _store.ReadAsync<AppSettings>("settings", ct) ?? new();
        var report = _activity.Calculate(snapshot, id, settings, DateTimeOffset.UtcNow, days, page, pageSize);
        return Ok(new
        {
            person = ApiResponseMapping.PersonDto(report.Person, snapshot),
            report.Activity,
            sources = report.Sources.Select(source => source with { Name = IsAdministrator ? source.Name : source.Provider.ToString() }).ToArray(),
            report.RequestCounts
        });
    }

    /// <summary>Updates reviewed person details and report entitlements.</summary>
    /// <param name="id">The stable identifier of the account, connection, rule or cleanup plan.</param>
    /// <param name="input">The validated request body supplied by the caller.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpPut("{id}")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> SavePersonAsync([FromRoute] string id, [FromBody] PersonInput input, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Length > 100 || input.Email?.Length > 254)
        {
            throw new ReportingException("Provide a name and a valid-length email address.");
        }
        using var lease = await _gate.EnterAsync(ct);
        var store = _store;
        var person = await store.ReadAsync<Person>(id, ct) ?? throw new ReportingException("Person not found.", 404);
        person.Name = input.Name.Trim();
        person.Email = string.IsNullOrWhiteSpace(input.Email) ? null : input.Email.Trim();
        person.NameOverridden = true;
        person.EmailOverridden = true;
        person.AllowedLibraryIds = input.AllowedLibraryIds.Distinct().ToArray();
        person.ReportEnabled = input.ReportEnabled;
        person.LibraryAccessConfirmed = input.LibraryAccessConfirmed;
        await store.WriteAsync(person, ct);
        await _cleanup.AuditAsync(Actor, "person.updated", person.Name, ct);
        return Ok();
    }

    /// <summary>Merges two reviewed profiles while retaining destination entitlements.</summary>
    /// <param name="id">The stable identifier of the account, connection, rule or cleanup plan.</param>
    /// <param name="input">The validated request body supplied by the caller.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpPost("{id}/merge")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> MergePeopleAsync([FromRoute] string id, [FromBody] MergeInput input, CancellationToken ct)
    {
        using var lease = await _gate.EnterAsync(ct);
        var store = _store;
        var person = await store.ReadAsync<Person>(id, ct) ?? throw new ReportingException("Person not found.", 404);
        var target = await store.ReadAsync<Person>(input.TargetPersonId, ct) ?? throw new ReportingException("Target person not found.", 404);
        if (person.Id == target.Id || person.MergedIntoId is not null || target.MergedIntoId is not null)
        {
            throw new ReportingException("Choose two distinct, unmerged people.");
        }
        person.MergedIntoId = target.Id;
        await store.WriteAsync(person, ct);
        await _cleanup.AuditAsync(Actor, "person.merged", person.Name + " → " + target.Name, ct);
        return Ok();
    }
}
