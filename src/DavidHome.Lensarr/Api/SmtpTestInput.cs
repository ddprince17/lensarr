using System.Text.Json.Serialization;

namespace DavidHome.Lensarr.Api;

/// <summary>Draft SMTP settings and the recipient of a test email; no settings are persisted.</summary>
/// <param name="Smtp">The SMTP settings to test; a blank password reuses the saved secret.</param>
/// <param name="Recipient">The email address that should receive the test message.</param>
public sealed record SmtpTestInput(
    [property: JsonRequired] SmtpInput Smtp,
    [property: JsonRequired] string Recipient);
