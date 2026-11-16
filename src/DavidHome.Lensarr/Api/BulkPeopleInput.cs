namespace DavidHome.Lensarr.Api;

/// <summary>Explicit people and optional reviewed preference changes.</summary>
/// <param name="Ids">Selected canonical person identifiers.</param>
/// <param name="LibraryAccessConfirmed">New confirmation state, or null to retain it.</param>
/// <param name="ReportEnabled">New notice inclusion state, or null to retain it.</param>
public sealed record BulkPeopleInput(string[] Ids, bool? LibraryAccessConfirmed, bool? ReportEnabled);
