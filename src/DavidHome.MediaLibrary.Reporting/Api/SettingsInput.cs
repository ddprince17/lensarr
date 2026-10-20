using System.Text.Json.Serialization;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Api;

/// <summary>Editable analytics, notice, AI and SMTP configuration.</summary>
/// <param name="SyncMinutes">The interval between complete provider synchronization attempts.</param>
/// <param name="MinimumPlaySeconds">The active viewing threshold for a qualified session play.</param>
/// <param name="NoticeDays">The required notice duration in days, captured at approval for a batch.</param>
/// <param name="ApplicationUrl">The saved public application root for report links; host-managed URLs retain the previous saved value.</param>
/// <param name="RequireNotices">Whether configured recipients must be informed before the approved notice period begins.</param>
/// <param name="AiEnabled">Whether administrators may request optional AI rule proposals.</param>
/// <param name="AiModel">The configured OpenAI model identifier that supports structured Responses output.</param>
/// <param name="AiKey">The submitted OpenAI credential; a blank update preserves the stored secret.</param>
/// <param name="Smtp">The editable SMTP sender and encrypted authentication settings.</param>
public record SettingsInput(
    int SyncMinutes,
    int MinimumPlaySeconds,
    int NoticeDays,
    [property: JsonRequired] string ApplicationUrl,
    bool RequireNotices,
    bool AiEnabled,
    [property: JsonRequired] string AiModel,
    string? AiKey,
    [property: JsonRequired] SmtpInput Smtp);
