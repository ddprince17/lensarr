using System.Text.Json.Serialization;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Api;

/// <summary>Editable SMTP settings; a blank password preserves the stored secret.</summary>
/// <param name="Host">The SMTP server hostname.</param>
/// <param name="Port">The SMTP service port.</param>
/// <param name="Security">The SMTP encryption mode, starttls or ssl.</param>
/// <param name="Username">The local login or configured SMTP authentication username.</param>
/// <param name="Password">The submitted password; a blank settings update preserves an existing encrypted secret.</param>
/// <param name="FromAddress">The validated sender email address.</param>
/// <param name="FromName">The sender display name shown in recipient notices.</param>
/// <param name="AllowSelfSignedCertificates">Whether to trust a self-signed SMTP certificate while retaining hostname, date and other validation checks.</param>
public record SmtpInput(
    [property: JsonRequired] string Host,
    int Port,
    [property: JsonRequired] string Security,
    [property: JsonRequired] string Username,
    string? Password,
    [property: JsonRequired] string FromAddress,
    [property: JsonRequired] string FromName,
    bool AllowSelfSignedCertificates);
