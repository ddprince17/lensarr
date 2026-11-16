using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Api;

/// <summary>Explicit people and optional reviewed preference changes.</summary>
/// <param name="AccessAction">An explicit automatic or empty-manual access choice.</param>
/// <param name="Ids">Selected canonical person identifiers.</param>
/// <param name="LibraryAccessConfirmed">New confirmation state, or null to retain it.</param>
/// <param name="ReportEnabled">New notice inclusion state, or null to retain it.</param>
public sealed record BulkPeopleInput(string[] Ids, bool? LibraryAccessConfirmed, bool? ReportEnabled, LibraryAccessAction? AccessAction = null);
