using System.Text.Json.Serialization;
using System.ComponentModel.DataAnnotations;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Api;

/// <summary>Local account creation or update; a missing password preserves an existing hash.</summary>
/// <param name="Username">The local login or configured SMTP authentication username.</param>
/// <param name="Password">The submitted password; a blank settings update preserves an existing encrypted secret.</param>
/// <param name="Role">The local authorization role, either admin or viewer.</param>
/// <param name="PersonId">The canonical person identifier, resolved through reviewed merge links.</param>
/// <param name="Disabled">Whether local sign-in and existing session cookies are revoked.</param>
public record AccountInput(
    [property: JsonRequired][Required, MinLength(3), MaxLength(64)] string Username,
    [MaxLength(128)] string? Password,
    [property: JsonRequired] string Role,
    string? PersonId,
    bool Disabled);
