namespace DavidHome.MediaLibrary.Reporting.Security;

/// <summary>Credential-free local account administration data.</summary>
/// <param name="Id">The Identity user identifier.</param>
/// <param name="Username">The local sign-in name.</param>
/// <param name="Role">The application role managed by Identity.</param>
/// <param name="PersonId">The reviewed media-person link.</param>
/// <param name="Disabled">Whether the administrator disabled sign-in.</param>
/// <param name="PersonName">The linked media person's display name.</param>
public sealed record AccountSummary(string Id, string Username, string Role, string? PersonId, bool Disabled, string? PersonName = null);
