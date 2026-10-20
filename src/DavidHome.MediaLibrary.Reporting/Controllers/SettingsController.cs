using Asp.Versioning;
using DavidHome.MediaLibrary.Reporting.Api;
using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.MediaLibrary.Reporting.Controllers;

/// <summary>Settings API actions with explicit authorization and injected services.</summary>
/// <param name="gate">The shared gate serializing operations that affect deletion decisions.</param>
/// <param name="store">Transactional application document persistence.</param>
/// <param name="cleanup">Reviewed cleanup workflows and audit operations.</param>
/// <param name="secrets">Persistent application secret protection.</param>
/// <param name="runtime">Validated host configuration and public URL precedence.</param>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/settings")]
public sealed class SettingsController(OperationGate gate, IReportingStore store, CleanupService cleanup, ISecretProtector secrets, ReportingRuntime runtime) : ReportingControllerBase
{
    private readonly OperationGate _gate = gate ?? throw new ArgumentNullException(nameof(gate));
    private readonly IReportingStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly CleanupService _cleanup = cleanup ?? throw new ArgumentNullException(nameof(cleanup));
    private readonly ISecretProtector _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
    private readonly ReportingRuntime _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));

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
        s.Smtp = new SmtpSettings
        {
            Host = input.Smtp.Host.Trim(),
            Port = input.Smtp.Port,
            Security = input.Smtp.Security,
            Username = input.Smtp.Username,
            FromAddress = input.Smtp.FromAddress,
            FromName = input.Smtp.FromName,
            PasswordCiphertext = string.IsNullOrEmpty(input.Smtp.Password) ? s.Smtp.PasswordCiphertext : secrets.Protect(input.Smtp.Password)
        };
        await store.WriteAsync(s, ct);
        await _cleanup.AuditAsync(Actor, "settings.updated", "Reporting, AI and SMTP preferences", ct);
        return await SettingsAsync(ct);
    }
}
