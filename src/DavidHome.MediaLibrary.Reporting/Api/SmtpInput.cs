using System.Text.Json.Serialization;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Api;

/// <summary>Editable SMTP settings; a blank password preserves the stored secret.</summary>
/// <param name="Host">The SMTP server hostname.</param>
/// <param name="Port">The SMTP service port.</param>
/// <param name="Security">The SMTP encryption mode, starttls or ssl; certificate validation remains enabled.</param>
/// <param name="Username">The local login or configured SMTP authentication username.</param>
/// <param name="Password">The submitted password; a blank settings update preserves an existing encrypted secret.</param>
/// <param name="FromAddress">The validated sender email address.</param>
/// <param name="FromName">The sender display name shown in recipient notices.</param>
public record SmtpInput(
    [property: JsonRequired] string Host,
    int Port,
    [property: JsonRequired] string Security,
    [property: JsonRequired] string Username,
    string? Password,
    [property: JsonRequired] string FromAddress,
    [property: JsonRequired] string FromName);
