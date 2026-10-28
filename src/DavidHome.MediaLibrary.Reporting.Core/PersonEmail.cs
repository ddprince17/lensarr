using System.Net.Mail;

namespace DavidHome.MediaLibrary.Reporting.Core;

/// <summary>Conservative, provider-independent comparison of complete email addresses.</summary>
public static class PersonEmail
{
    /// <summary>Normalizes a valid mailbox without treating aliases or similar names as the same address.</summary>
    /// <param name="email">The optional imported or reviewed email address.</param>
    /// <returns>A trimmed case-insensitive comparison value, or null when no valid address exists.</returns>
    public static string? Normalize(string? email)
    {
        var value = email?.Trim();
        return value is { Length: > 0 and <= 254 } && MailAddress.TryCreate(value, out var parsed) &&
            parsed.Address.Equals(value, StringComparison.OrdinalIgnoreCase) ? value.ToLowerInvariant() : null;
    }
}
