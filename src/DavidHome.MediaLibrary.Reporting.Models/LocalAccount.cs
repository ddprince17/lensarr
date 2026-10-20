namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>A local sign-in account with hashed credentials, role and cookie revocation state.</summary>
public record LocalAccount : Entity
{
    /// <summary>The local login or configured SMTP authentication username.</summary>
    public string Username { get; set; } = "";
    /// <summary>A salted password hash; plaintext passwords are never persisted.</summary>
    public string PasswordHash { get; set; } = "";
    /// <summary>The local authorization role, either admin or viewer.</summary>
    public string Role { get; set; } = "viewer";
    /// <summary>The canonical person identifier, resolved through reviewed merge links.</summary>
    public string? PersonId { get; set; }
    /// <summary>Consecutive failed sign-in attempts used for persisted account lockout.</summary>
    public int FailedAttempts { get; set; }
    /// <summary>The end of a temporary account lockout, or null when not locked.</summary>
    public DateTimeOffset? LockedUntil { get; set; }
    /// <summary>Whether local sign-in and existing session cookies are revoked.</summary>
    public bool Disabled { get; set; }
    /// <summary>The current cookie-revocation value, changed when account access changes.</summary>
    public string SecurityStamp { get; set; } = Guid.NewGuid().ToString("N");
}
