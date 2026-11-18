using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace DavidHome.Lensarr.Models;

/// <summary>A single optional readiness email whose delivery is never retried implicitly.</summary>
public sealed record CleanupReadyNotification : Entity
{
    /// <summary>Identifies one readiness email for this exact plan revision and purpose.</summary>
    public static string ForPlan(CleanupBatch batch) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat("cleanup-ready:", batch.Id, ":", batch.Revision.ToString(CultureInfo.InvariantCulture)))));
    /// <summary>The ready plan associated with this notification.</summary>
    public string BatchId { get; init; } = "";
    /// <summary>The plan revision represented by this readiness notification.</summary>
    public int Revision { get; init; }
    /// <summary>The explicit administrator recipient.</summary>
    public string Recipient { get; init; } = "";
    /// <summary>The persisted email delivery state.</summary>
    public DeliveryStatus Status { get; set; }
    /// <summary>When this readiness email was created.</summary>
    public DateTimeOffset CreatedAt { get; init; }
    /// <summary>When SMTP accepted this email.</summary>
    public DateTimeOffset? SentAt { get; set; }
    /// <summary>Safe recovery instructions when delivery did not complete.</summary>
    public string? Error { get; set; }
    /// <summary>The SMTP-only claim that owns this submission; lost claims are never automatically resent.</summary>
    public string? SmtpClaimId { get; set; }
    /// <summary>The durable claim time recorded before any transport I/O.</summary>
    public DateTimeOffset? SmtpAttemptedAt { get; set; }
}
