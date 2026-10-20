using System.Text.Json.Serialization;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Api;

/// <summary>Credentials for a local sign-in attempt.</summary>
/// <param name="Username">The local login or configured SMTP authentication username.</param>
/// <param name="Password">The submitted password; a blank settings update preserves an existing encrypted secret.</param>
public record LoginInput([property: JsonRequired] string Username, [property: JsonRequired] string Password);
