namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>A credential-free account choice and its canonical profile destination.</summary>
/// <param name="Id">The application account identifier.</param>
/// <param name="ConnectionId">The importing connection identifier.</param>
/// <param name="ExternalId">The provider account identifier.</param>
/// <param name="Name">The resolved account display name.</param>
/// <param name="Email">The available account email address.</param>
/// <param name="IdentityResolved">Whether provider identity details have been retrieved.</param>
/// <param name="IsManaged">Whether the provider manages this account as a local profile.</param>
/// <param name="JoinedAt">The reported membership start date.</param>
/// <param name="ExpiresAt">The reported membership expiration date.</param>
/// <param name="MembershipStatus">The provider membership status, when available.</param>
/// <param name="Provider">The platform name.</param>
/// <param name="ConnectionName">The configured connection name.</param>
/// <param name="PersonId">The canonical destination profile identifier.</param>
/// <param name="PersonName">The canonical destination profile display name.</param>
public sealed record LinkedAccountChoice(string Id, string ConnectionId, string ExternalId, string Name, string? Email,
    bool IdentityResolved, bool IsManaged, DateTimeOffset? JoinedAt, DateTimeOffset? ExpiresAt, string? MembershipStatus,
    string Provider, string ConnectionName, string PersonId, string? PersonName);
