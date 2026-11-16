using System.Text.Json.Serialization;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Api;

/// <summary>Reviewed contact information and confirmed library access for reports.</summary>
/// <param name="Name">The display name shown to the administrator or recipient.</param>
/// <param name="Email">The reviewed or provider-reported email address; reports require an explicit recipient mapping.</param>
/// <param name="AllowedLibraryIds">Confirmed connection-qualified library keys; an explicit wildcard permits all libraries.</param>
/// <param name="ReportEnabled">Whether this person is configured to receive planned-removal notices.</param>
/// <param name="LibraryAccess">Optional revision-checked typed access selection.</param>
/// <param name="LibraryAccessConfirmed">Whether an administrator reviewed this person&apos;s report content entitlements.</param>
public record PersonInput(
    [property: JsonRequired] string Name,
    string? Email,
    string[]? AllowedLibraryIds,
    bool ReportEnabled,
    bool LibraryAccessConfirmed,
    PersonLibraryAccessInput? LibraryAccess = null);
