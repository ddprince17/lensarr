using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Immutable host settings for demo isolation, diagnostic retention and public URL precedence.</summary>
/// <param name="DemoMode">Whether provider mutations and external calls are replaced or blocked for the isolated demo.</param>
/// <param name="SyncHistoryRetentionDays">The maximum age of retained import diagnostic records.</param>
/// <param name="ApplicationUrl">An optional host-configured public URL taking precedence over the saved setting.</param>
/// <param name="PermissionFreshnessHours">Maximum age of verified automatic permissions before reads temporarily fail closed.</param>
/// <param name="EmailItemLimit">The total planned items displayed across both email sections.</param>
public record ReportingRuntime(bool DemoMode, int SyncHistoryRetentionDays = 30, string? ApplicationUrl = null, int EmailItemLimit = 10, int PermissionFreshnessHours = 24)
{
    /// <summary>Host-managed SMTP pacing and retry bounds, independent of editable credentials.</summary>
    public SmtpDeliveryOptions SmtpDelivery { get; init; } = new();
    /// <summary>Hours before the captured wait deadline to prepare provisional stable evidence.</summary>
    public int CleanupReviewLeadHours { get; init; } = 4;
    /// <summary>Whether host configuration manages the public URL instead of the Settings editor.</summary>
    public bool ApplicationUrlManaged => !string.IsNullOrWhiteSpace(ApplicationUrl);

    /// <summary>Resolves the public URL without overwriting the saved administrator preference.</summary>
    /// <param name="savedUrl">The public URL saved through the Settings editor.</param>
    /// <returns>The normalized host override, or the saved URL when no override is configured.</returns>
    public string ResolveApplicationUrl(string savedUrl) => ApplicationUrlManaged ? ApplicationUrl!.Trim().TrimEnd('/') : savedUrl;
}
