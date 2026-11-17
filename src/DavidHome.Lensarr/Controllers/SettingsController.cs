using Asp.Versioning;
using DavidHome.Lensarr.Api;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MimeKit;

namespace DavidHome.Lensarr.Controllers;

/// <summary>Settings API actions with explicit authorization and injected services.</summary>
/// <param name="gate">The shared gate serializing operations that affect deletion decisions.</param>
/// <param name="store">Transactional application document persistence.</param>
/// <param name="cleanup">Reviewed cleanup workflows and audit operations.</param>
/// <param name="secrets">Persistent application secret protection.</param>
/// <param name="runtime">Validated host configuration and public URL precedence.</param>
/// <param name="sender">The SMTP sender used to submit configuration test emails.</param>
/// <param name="dispatch">Cross-process SMTP pacing shared with notices and readiness mail.</param>
/// <param name="session">Supervised bounded transport and SMTP-only lease renewal.</param>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/settings")]
public sealed class SettingsController(OperationGate gate, IReportingStore store, CleanupService cleanup, ISecretProtector secrets, ReportingRuntime runtime, IReportSender sender, SmtpDispatchLease dispatch, SmtpDispatchSession session) : ReportingControllerBase
{
    private readonly OperationGate _gate = gate ?? throw new ArgumentNullException(nameof(gate));
    private readonly IReportingStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly CleanupService _cleanup = cleanup ?? throw new ArgumentNullException(nameof(cleanup));
    private readonly ISecretProtector _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
    private readonly ReportingRuntime _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
    private readonly IReportSender _sender = sender ?? throw new ArgumentNullException(nameof(sender));

    /// <summary>Reads or updates administrator reporting, AI and email preferences with secret redaction.</summary>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpGet]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> SettingsAsync(CancellationToken ct)
    {
        var s = await _store.ReadAsync<AppSettings>("settings", ct) ?? new();
        return Ok(new
        {
            s.SyncMinutes,
            s.MinimumPlaySeconds,
            s.NoticeDays,
            applicationUrl = _runtime.ResolveApplicationUrl(s.ApplicationUrl),
            _runtime.ApplicationUrlManaged,
            s.RequireNotices,
            s.AiEnabled,
            s.AiModel,
            hasAiKey = s.AiKeyCiphertext.Length > 0,
            smtp = new
            {
                s.Smtp.Host,
                s.Smtp.Port,
                s.Smtp.Security,
                s.Smtp.AllowSelfSignedCertificates,
                s.Smtp.Username,
                s.Smtp.FromAddress,
                s.Smtp.FromName,
                hasPassword = s.Smtp.PasswordCiphertext.Length > 0
            }
        });
    }

    /// <summary>Reads or updates administrator reporting, AI and email preferences with secret redaction.</summary>
    /// <param name="input">The validated request body supplied by the caller.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>The HTTP result for the requested reporting operation.</returns>
    [HttpPut]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> SaveSettingsAsync([FromBody] SettingsInput input, CancellationToken ct)
    {
        if (input.SyncMinutes is < 5 or > 1440 || input.MinimumPlaySeconds is < 30 or > 3600 || input.NoticeDays is < 0 or > 365 ||
            input.Smtp.Port is < 1 or > 65535 || input.Smtp.Security is not ("ssl" or "starttls") || input.AiModel.Length > 200 ||
            input.ApplicationUrl.Length > 2000 || input.Smtp.Host.Length > 253)
        {
            throw new ReportingException("Invalid reporting interval, playback threshold, notice period or provider setting.");
        }
        if (input.ApplicationUrl.Length > 0)
        {
            ApiValidation.ValidateUrl(input.ApplicationUrl);
        }
        using var lease = await _gate.EnterAsync(ct);
        var store = _store;
        var s = await store.ReadAsync<AppSettings>("settings", ct) ?? new();
        var secrets = _secrets;
        s.SyncMinutes = input.SyncMinutes;
        s.MinimumPlaySeconds = input.MinimumPlaySeconds;
        s.NoticeDays = input.NoticeDays;
        if (!_runtime.ApplicationUrlManaged)
        {
            s.ApplicationUrl = input.ApplicationUrl.Trim().TrimEnd('/');
        }
        s.RequireNotices = input.RequireNotices;
        s.AiEnabled = input.AiEnabled;
        s.AiModel = input.AiModel.Trim();
        if (!string.IsNullOrEmpty(input.AiKey))
        {
            s.AiKeyCiphertext = secrets.Protect(input.AiKey.Trim());
        }
        s.Smtp = BuildSmtpSettings(input.Smtp, s.Smtp.PasswordCiphertext);
        await store.WriteAsync(s, ct);
        await _cleanup.AuditAsync(Actor, "settings.updated", "Reporting, AI and SMTP preferences", ct);
        return await SettingsAsync(ct);
    }

    /// <summary>Submits a test email using draft SMTP settings without saving them.</summary>
    /// <param name="input">The SMTP configuration and test recipient supplied by the administrator.</param>
    /// <param name="ct">Cancellation requested by the HTTP client or host shutdown.</param>
    /// <returns>Confirmation that the SMTP server accepted the test message.</returns>
    [HttpPost("smtp/test")]
    [Authorize(Policy = "admin")]
    public async Task<IActionResult> TestSmtpAsync([FromBody] SmtpTestInput input, CancellationToken ct)
    {
        if (_runtime.DemoMode)
        {
            throw new ReportingException("SMTP tests are disabled in the isolated demo.");
        }
        if (string.IsNullOrWhiteSpace(input.Smtp.Host) || input.Smtp.Host.Length > 253 ||
            input.Smtp.Port is < 1 or > 65535 || input.Smtp.Security is not ("ssl" or "starttls"))
        {
            throw new ReportingException("Configure an SMTP host, a port between 1 and 65535, and STARTTLS or TLS on connect.");
        }
        if (!MailboxAddress.TryParse(input.Recipient, out _) || !MailboxAddress.TryParse(input.Smtp.FromAddress, out _))
        {
            throw new ReportingException("Configure valid recipient and sender email addresses.");
        }
        var saved = await _store.ReadAsync<AppSettings>("settings", ct) ?? new();
        var smtp = BuildSmtpSettings(input.Smtp, saved.Smtp.PasswordCiphertext);
        var owner = await dispatch.TryAcquireAsync(ct);
        if (owner is null)
        {
            throw new ReportingException("SMTP is busy or observing its configured send interval. Try this test again shortly; no message was submitted.", 429);
        }
        DateTimeOffset? deferUntil = null;
        try
        {
            await session.SubmitAsync(owner, token => _sender.SendAsync(new ReportDelivery
            {
                Recipient = input.Recipient.Trim(),
                Subject = "Lensarr SMTP test",
                Html = "<p>This is a test email from Lensarr.</p><p>If you received this message, your SMTP configuration is working.</p>",
                CreatedAt = DateTimeOffset.UtcNow
            }, smtp, token), ct);
        }
        catch (SmtpSubmissionException exception) when (exception.Temporary)
        {
            deferUntil = dispatch.CooldownUntil(exception.RetryAfter);
            throw;
        }
        finally
        {
            await dispatch.ReleaseAsync(owner, deferUntil, CancellationToken.None);
        }
        return Ok(new { message = "The SMTP server accepted the test email. Check the recipient's inbox." });
    }

    private SmtpSettings BuildSmtpSettings(SmtpInput input, string savedPasswordCiphertext) => new()
    {
        Host = input.Host.Trim(),
        Port = input.Port,
        Security = input.Security,
        AllowSelfSignedCertificates = input.AllowSelfSignedCertificates,
        Username = input.Username,
        FromAddress = input.FromAddress,
        FromName = input.FromName,
        PasswordCiphertext = string.IsNullOrEmpty(input.Password) ? savedPasswordCiphertext : _secrets.Protect(input.Password)
    };
}
