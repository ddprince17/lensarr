using System.ComponentModel.DataAnnotations;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Configuration;

/// <summary>Validated host configuration bound from the Reporting section at startup.</summary>
public sealed class ReportingOptions : IValidatableObject
{
    /// <summary>The host configuration section bound at application startup.</summary>
    public const string SectionName = "Reporting";

    /// <summary>The private data directory, defaulting to Lensarr under the current user's local application data folder. Explicit relative paths resolve against the host content root.</summary>
    [Required(ErrorMessage = "A writable data directory is required. Configure Reporting:DataPath if the user's local application data folder is unavailable.")]
    public string DataPath { get; set; } = GetDefaultDataPath();

    /// <summary>Whether provider mutations and external calls are replaced or blocked for the isolated demo.</summary>
    public bool DemoMode { get; set; }

    /// <summary>Whether session and antiforgery cookies require HTTPS.</summary>
    public bool SecureCookies { get; set; }

    /// <summary>An optional public application URL overriding the saved setting; configurable with Reporting__ApplicationUrl.</summary>
    [MaxLength(2000)]
    public string? ApplicationUrl { get; set; }

    /// <summary>Import diagnostic retention in days; configurable with Reporting__SyncHistoryRetentionDays.</summary>
    [Range(1, 3650)]
    public int SyncHistoryRetentionDays { get; set; } = 30;

    /// <summary>Automatic permission freshness in hours; Reporting__PermissionFreshnessHours, default 24, permitted 1–720.</summary>
    [Range(1, 720)]
    public int PermissionFreshnessHours { get; set; } = 24;

    /// <summary>Provisional cleanup review preparation lead time; Reporting__CleanupReviewLeadHours, default 4, permitted 1–168.</summary>
    [Range(1, 168)]
    public int CleanupReviewLeadHours { get; set; } = 4;

    /// <summary>Total planned items displayed per email; Reporting__EmailItemLimit overrides the default ten.</summary>
    [Range(1, 100, ErrorMessage = "Reporting:EmailItemLimit must be between 1 and 100.")]
    public int EmailItemLimit { get; set; } = 10;

    /// <summary>Host-managed global SMTP pacing and retry bounds, configurable through Reporting__SmtpDelivery__ fields.</summary>
    [Required]
    public SmtpDeliveryOptions SmtpDelivery { get; set; } = new();

    /// <summary>Rejects unsupported public URL overrides before starting the application.</summary>
    /// <param name="validationContext">The host options validation context.</param>
    /// <returns>Validation failures for a nonempty override with an unsupported URL shape.</returns>
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        var deliveryErrors = new List<ValidationResult>();
        if (SmtpDelivery is not null)
        {
            Validator.TryValidateObject(SmtpDelivery, new ValidationContext(SmtpDelivery), deliveryErrors, validateAllProperties: true);
            foreach (var error in deliveryErrors)
            {
                yield return new ValidationResult("Reporting:SmtpDelivery: " + error.ErrorMessage, error.MemberNames);
            }
            if (SmtpDelivery.MaximumRetryDelaySeconds < SmtpDelivery.RetryDelaySeconds)
            {
                yield return new ValidationResult("Reporting:SmtpDelivery:MaximumRetryDelaySeconds must be at least RetryDelaySeconds.", [nameof(SmtpDelivery)]);
            }
        }
        if (!string.IsNullOrWhiteSpace(ApplicationUrl) &&
            (!Uri.TryCreate(ApplicationUrl.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
                uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0))
        {
            yield return new ValidationResult("Reporting:ApplicationUrl must be an absolute HTTP(S) URL without credentials, query parameters or a fragment.", [nameof(ApplicationUrl)]);
        }
    }

    private static string GetDefaultDataPath()
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
        return Path.IsPathFullyQualified(root) ? Path.Combine(root, "Lensarr") : string.Empty;
    }
}
