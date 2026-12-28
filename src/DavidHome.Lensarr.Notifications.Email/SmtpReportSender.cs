using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Models;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;

namespace DavidHome.Lensarr.Notifications.Email;

/// <summary>Submits removal notices through TLS SMTP with deterministic message identifiers.</summary>
/// <param name="secrets">Persistent application secret protection.</param>
/// <param name="diagnostics">Redacts SMTP credentials and the private bearer from failures.</param>
/// <param name="logger">Credential-safe evidence when disconnect fails after known acceptance.</param>
/// <param name="notices">Purpose-separated private mail protection; operational test/readiness messages have no private envelope.</param>
public sealed class SmtpReportSender(ISecretProtector secrets, IExceptionDiagnostics diagnostics, ILogger<SmtpReportSender> logger, INoticeProtection? notices = null) : IReportSender
{
    private readonly ISecretProtector _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
    private readonly IExceptionDiagnostics _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
    /// <summary>Submits a prepared notice through TLS SMTP using the administrator's certificate trust preference.</summary>
    /// <param name="delivery">The persisted, prepared recipient removal notice.</param>
    /// <param name="settings">Editable application analytics or provider configuration.</param>
    /// <param name="ct">Cancellation requested by the caller or host shutdown.</param>
    /// <returns>A task that completes when the operation finishes.</returns>
    public async Task SendAsync(ReportDelivery delivery, SmtpSettings settings, CancellationToken ct)
    {
        if (!MailboxAddress.TryParse(delivery.Recipient, out var recipient) || !MailboxAddress.TryParse(settings.FromAddress, out var from))
        {
            throw new SmtpSubmissionException("Configure valid recipient and sender email addresses.", false, reason: SmtpFailureReason.Configuration);
        }
        var security = settings.Security switch
        {
            "starttls" => SecureSocketOptions.StartTls,
            "ssl" => SecureSocketOptions.SslOnConnect,
            _ => throw new SmtpSubmissionException("SMTP requires STARTTLS or TLS on connect.", false, reason: SmtpFailureReason.Configuration)
        };
        var message = new MimeMessage();
        message.MessageId = delivery.Id + "@lensarr.local";
        message.From.Add(new MailboxAddress(settings.FromName, from.Address));
        message.To.Add(recipient);
        message.Subject = delivery.Subject;
        var content = delivery.NoticeContentCiphertext.Length == 0 ? null :
            (notices ?? throw new InvalidOperationException("Private notice mail protection is not configured.")).ReadMail(delivery.NoticeContentCiphertext);
        var noticeSecret = content?.Token is null ? "" : _secrets.Protect(content.Token);
        var keepSecret = content?.KeepProof is null ? "" : _secrets.Protect(content.KeepProof);
        message.Body = new BodyBuilder
        {
            HtmlBody = content?.Html ?? delivery.Html,
            TextBody = content?.Text ?? delivery.PlainTextBody
        }.ToMessageBody();
        using var client = new SmtpClient();
        client.Timeout = 60000;
        if (settings.AllowSelfSignedCertificates)
        {
            client.ServerCertificateValidationCallback = (_, certificate, chain, errors) => SmtpCertificateValidator.Validate(certificate, chain, errors);
        }
        await ExecuteSmtpAsync(() => client.ConnectAsync(settings.Host, settings.Port, security, ct), settings, "connection", noticeSecret, keepSecret).ConfigureAwait(false);
        if (settings.Username.Length > 0)
        {
            var password = _secrets.Unprotect(settings.PasswordCiphertext);
            await ExecuteSmtpAsync(() => client.AuthenticateAsync(settings.Username, password, ct), settings, "authentication", noticeSecret, keepSecret).ConfigureAwait(false);
        }
        await ExecuteSmtpAsync(() => client.SendAsync(message, ct), settings, "message submission", noticeSecret, keepSecret).ConfigureAwait(false);
        // SMTP acceptance is persisted separately from delivery to an inbox.
        try
        {
            await client.DisconnectAsync(true, ct).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            // SendAsync already returned a positive SMTP acceptance; a broken QUIT must never authorize resending it.
            var provider = new Connection { SecretCiphertext = settings.PasswordCiphertext, PlexAccountSecretCiphertext = noticeSecret };
            logger.LogWarning(_diagnostics.Sanitize(exception, provider, keepSecret),
                "SMTP accepted delivery {DeliveryId}; disconnect failed after acceptance. This notice must not be resent.", delivery.Id);
        }
    }

    private async Task ExecuteSmtpAsync(Func<Task> operation, SmtpSettings settings, string step, string noticeSecret, string keepSecret)
    {
        try
        {
            await operation().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SocketException or IOException or SslHandshakeException or
            AuthenticationException or SmtpCommandException or SmtpProtocolException or NotSupportedException)
        {
            var provider = new Connection { SecretCiphertext = settings.PasswordCiphertext, PlexAccountSecretCiphertext = noticeSecret };
            var diagnostic = _diagnostics.Sanitize(ex, provider, keepSecret);
            var message = _diagnostics.SanitizeText(FailureMessage(ex, settings, step), provider, keepSecret);
            var command = ex as SmtpCommandException;
            if (step != "message submission" || command is not null && (int)command.StatusCode is >= 400 and < 600 &&
                command.ErrorCode is SmtpErrorCode.SenderNotAccepted or SmtpErrorCode.RecipientNotAccepted or SmtpErrorCode.MessageNotAccepted)
            {
                int? code = command is null ? null : (int)command.StatusCode;
                var temporary = code is >= 400 and < 500 || code is null && ex is SocketException or IOException;
                var reason = command?.ErrorCode switch
                {
                    SmtpErrorCode.SenderNotAccepted => SmtpFailureReason.Sender,
                    SmtpErrorCode.RecipientNotAccepted => SmtpFailureReason.Recipient,
                    SmtpErrorCode.MessageNotAccepted => SmtpFailureReason.Message,
                    _ when step == "authentication" => SmtpFailureReason.Authentication,
                    _ when ex is NotSupportedException => SmtpFailureReason.Configuration,
                    _ => SmtpFailureReason.Connection
                };
                throw new SmtpSubmissionException(message, temporary, code, innerException: diagnostic, reason: reason);
            }
            throw new ReportingException(message, 502, diagnostic);
        }
    }

    private static string FailureMessage(Exception exception, SmtpSettings settings, string step)
    {
        var security = settings.Security == "ssl" ? "TLS on connect" : "STARTTLS";
        var advice = exception switch
        {
            SocketException socket => SocketAdvice(socket),
            SslHandshakeException => "TLS negotiation failed. Check the port and security mode, and the server certificate's hostname, trust and expiration.",
            AuthenticationException => "The server refused authentication. Check the username and password, app-password requirements, and whether SMTP authentication is enabled for this account.",
            SmtpCommandException command => $"The server returned SMTP {(int)command.StatusCode} ({command.ErrorCode}). {CommandAdvice(command)}",
            NotSupportedException => "The server does not support the requested TLS or authentication method. Check the security mode, port and server capabilities.",
            SmtpProtocolException => "The server returned an invalid or unexpected SMTP response. Check the host, port and security mode.",
            IOException { InnerException: SocketException socket } => SocketAdvice(socket),
            _ => $"The SMTP connection was interrupted (I/O error 0x{exception.HResult:X8}). Check network availability and server timeouts."
        };
        var outcome = step == "disconnect" || (step == "message submission" && exception is not SmtpCommandException)
            ? " The message may already have been accepted; check the recipient's inbox before retrying."
            : "";
        // Omit oversized provider text in full; truncating it before redaction could expose part of a credential.
        var response = exception.Message.Length <= 4096 ? exception.Message : "[Server response omitted because it exceeded the diagnostic limit.]";
        return $"SMTP {step} failed for {settings.Host}:{settings.Port} ({security}). {advice}{outcome}\nServer detail: {response}";
    }

    private static string SocketAdvice(SocketException socket)
    {
        var advice = socket.SocketErrorCode switch
        {
            SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain => "The SMTP hostname could not be resolved. Check the host and DNS configuration.",
            SocketError.ConnectionRefused => "The server refused the connection. Check that SMTP is listening on this port and the firewall allows access.",
            SocketError.TimedOut => "The connection timed out. Check the host, port, firewall and server availability.",
            _ => "The server could not be reached or the connection was interrupted. Check network connectivity and firewall rules."
        };
        return $"{advice} Socket error: {socket.SocketErrorCode} (native code {socket.NativeErrorCode}).";
    }

    private static string CommandAdvice(SmtpCommandException command) => command.ErrorCode switch
    {
        SmtpErrorCode.SenderNotAccepted => "Check Sender email and which sender addresses this account is allowed to use.",
        SmtpErrorCode.RecipientNotAccepted => "Check the recipient address and the account's relay permissions.",
        SmtpErrorCode.MessageNotAccepted => "Check sending limits, relay permissions and the server's message policy.",
        _ => "Check the server response and its SMTP configuration."
    };
}
