namespace DavidHome.Lensarr.Models;

/// <summary>Whitelisted notice preparation metadata; never derived from provider text.</summary>
public enum NoticePreparationReason
{
    /// <summary>A stable sanitized preparation reason.</summary>
    AccessChanged,
    /// <summary>A stable sanitized preparation reason.</summary>
    IdentityChanged,
    /// <summary>A stable sanitized preparation reason.</summary>
    IdentityUnverified,
    /// <summary>A stable sanitized preparation reason.</summary>
    NoticesDisabled,
    /// <summary>A stable sanitized preparation reason.</summary>
    AccessStale,
    /// <summary>A stable sanitized preparation reason.</summary>
    AccessUnavailable,
    /// <summary>A stable sanitized preparation reason.</summary>
    FrozenSelectionUnauthorized,
    /// <summary>A stable sanitized preparation reason.</summary>
    MissingEmail,
    /// <summary>A stable sanitized preparation reason.</summary>
    SystemIdentity,
    /// <summary>A stable sanitized preparation reason.</summary>
    EmailMismatch,
    /// <summary>A stable sanitized preparation reason.</summary>
    PreferencesChanged,
    /// <summary>A stable sanitized preparation reason.</summary>
    MessageUnavailable,
    /// <summary>A stable sanitized preparation reason.</summary>
    PlanChanged,
    /// <summary>A stable sanitized preparation reason.</summary>
    ConfigurationChanged,
    /// <summary>A stable sanitized preparation reason.</summary>
    DeliveryChanged,
    /// <summary>A stable sanitized preparation reason.</summary>
    FrozenSelectionChanged,
    /// <summary>A stable sanitized preparation reason.</summary>
    HistoryPresent,
    /// <summary>A stable sanitized preparation reason.</summary>
    ReviewChanged,
    /// <summary>A stable sanitized preparation reason.</summary>
    ReviewUnavailable,
    /// <summary>SMTP is not configured; recipient review cannot repair this.</summary>
    SmtpNotConfigured,
    /// <summary>The trusted application root cannot produce a recipient link.</summary>
    PublicUrlUnavailable
}
