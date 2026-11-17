using System.ComponentModel.DataAnnotations;

namespace DavidHome.Lensarr.Models;

/// <summary>Host-configured bounds for the single globally paced SMTP dispatcher.</summary>
public sealed record SmtpDeliveryOptions
{
    /// <summary>Minimum seconds between SMTP starts across plans; zero explicitly disables spacing.</summary>
    [Range(0, 3600)]
    public int MinimumIntervalSeconds { get; init; } = 2;

    /// <summary>Fallback delay after a proven temporary rejection, before bounded exponential backoff.</summary>
    [Range(1, 86400)]
    public int RetryDelaySeconds { get; init; } = 60;

    /// <summary>Maximum delay between automatic retries, never an extension of a notice deadline.</summary>
    [Range(1, 86400)]
    public int MaximumRetryDelaySeconds { get; init; } = 3600;

    /// <summary>Maximum total SMTP attempts for a notice, including the first attempt.</summary>
    [Range(1, 10)]
    public int MaximumAttempts { get; init; } = 5;
}
