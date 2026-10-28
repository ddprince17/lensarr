using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using System.Net.Sockets;

namespace DavidHome.Lensarr.Notifications.Email;

/// <summary>Submits removal notices through TLS SMTP with deterministic message identifiers.</summary>
/// <param name="secrets">Persistent application secret protection.</param>
/// <param name="diagnostics">Redacts the SMTP password, including unsaved test credentials, from failures.</param>
public sealed class SmtpReportSender(ISecretProtector secrets, IExceptionDiagnostics diagnostics) : IReportSender
{
    private readonly ISecretProtector _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
    private readonly IExceptionDiagnostics _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
    /// <summary>Submits a prepared removal notice through TLS SMTP without bypassing certificate validation.</summary>
    /// <param name="delivery">The persisted, prepared recipient removal notice.</param>
    /// <param name="settings">Editable application analytics or provider configuration.</param>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>A task that completes when the operation finishes.</returns>
    public async Task SendAsync(ReportDelivery delivery, SmtpSettings settings, CancellationToken ct)
    {
        if (!MailboxAddress.TryParse(delivery.Recipient, out var recipient) || !MailboxAddress.TryParse(settings.FromAddress, out var from))
        {
            throw new ReportingException("Configure valid recipient and sender email addresses.");
        }
        var security = settings.Security switch
        {
            "starttls" => SecureSocketOptions.StartTls,
            "ssl" => SecureSocketOptions.SslOnConnect,
            _ => throw new ReportingException("SMTP requires STARTTLS or TLS on connect.")
        };
        var message = new MimeMessage();
        message.MessageId = delivery.Id + "@lensarr.local";
        message.From.Add(new MailboxAddress(settings.FromName, from.Address));
        message.To.Add(recipient);
        message.Subject = delivery.Subject;
        message.Body = new BodyBuilder { HtmlBody = delivery.Html }.ToMessageBody();
        using var client = new SmtpClient();
        client.Timeout = 60000;
        await ExecuteSmtpAsync(() => client.ConnectAsync(settings.Host, settings.Port, security, ct), settings).ConfigureAwait(false);
        if (settings.Username.Length > 0)
        {
            var password = _secrets.Unprotect(settings.PasswordCiphertext);
            await ExecuteSmtpAsync(() => client.AuthenticateAsync(settings.Username, password, ct), settings).ConfigureAwait(false);
        }
        await ExecuteSmtpAsync(() => client.SendAsync(message, ct), settings).ConfigureAwait(false);
        // SMTP acceptance is persisted separately from delivery to an inbox.
        await ExecuteSmtpAsync(() => client.DisconnectAsync(true, ct), settings).ConfigureAwait(false);
    }

    private async Task ExecuteSmtpAsync(Func<Task> operation, SmtpSettings settings)
    {
        try
        {
            await operation().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SocketException or IOException or SslHandshakeException or
            AuthenticationException or SmtpCommandException or SmtpProtocolException or NotSupportedException)
        {
            var diagnostic = _diagnostics.Sanitize(ex, new Connection { SecretCiphertext = settings.PasswordCiphertext });
            throw new ReportingException("SMTP connection, authentication or submission failed. Verify the server settings and delivery outcome.", 502, diagnostic);
        }
    }
}
