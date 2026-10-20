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
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/people")]
public sealed class PeopleController(
    OperationGate gate,
    IReportingStore store,
    AccountService accounts,
    CatalogService catalog,
    AnalyticsService analytics,
    CleanupService cleanup) : ReportingControllerBase
{
    private readonly OperationGate _gate = gate ?? throw new ArgumentNullException(nameof(gate));
    private readonly IReportingStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly AccountService _accounts = accounts ?? throw new ArgumentNullException(nameof(accounts));
    private readonly CatalogService _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
    private readonly AnalyticsService _analytics = analytics ?? throw new ArgumentNullException(nameof(analytics));
    private readonly CleanupService _cleanup = cleanup ?? throw new ArgumentNullException(nameof(cleanup));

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
