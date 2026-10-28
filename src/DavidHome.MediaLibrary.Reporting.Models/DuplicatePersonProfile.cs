namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>Basic profile information for an administrator's duplicate review, without playback scans.</summary>
/// <param name="Id">The canonical profile identifier.</param>
/// <param name="Name">The profile's display name.</param>
/// <param name="Email">The current profile email, which may differ from an account's matching email.</param>
/// <param name="Providers">The linked platform kinds.</param>
/// <param name="ReportEnabled">Whether removal notices are enabled on this profile.</param>
/// <param name="LibraryAccessConfirmed">Whether its library access has been reviewed.</param>
public sealed record DuplicatePersonProfile(string Id, string Name, string? Email, ProviderKind[] Providers,
    bool ReportEnabled, bool LibraryAccessConfirmed);
