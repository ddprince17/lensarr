using System.Text.Json.Serialization;

namespace DavidHome.Lensarr.Models;

/// <summary>A hash-addressed read capability; only newly issued mail may add an independent purpose-bound keep proof.</summary>
public sealed record PublicNoticeGrant : Entity
{
    /// <summary>An explicit new-recipient approval reference; null retains all original capture rules without fallback.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RecipientAcknowledgementId { get; init; }
    /// <summary>The complete domain-separated frozen scope bound to that explicit approval.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RecipientAcknowledgementScope { get; init; }
    /// <summary>New-send-only binding to the exact current recipient scope; never used to replace an old acknowledgement reference.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CurrentNoticeScopeCapture? CurrentNoticeScopeCapture { get; init; }

    /// <summary>Purpose-bound hash of an independent keep-write proof; empty keeps legacy links read-only.</summary>
    public string KeepProofHash { get; init; } = "";
    /// <summary>The trusted configured origin captured only when issuing a new keep capability.</summary>
    public string KeepOrigin { get; init; } = "";
    /// <summary>Ordered purpose-bound fingerprints of the exact issued content and selected target for keep writes.</summary>
    public string[] KeepItemProofs { get; init; } = [];
    /// <summary>The captured cleanup plan.</summary>
    public string BatchId { get; init; } = "";
    /// <summary>The captured notice revision.</summary>
    public int Revision { get; init; }
    /// <summary>The captured notice-stage generation, preventing a later phase cycle from reviving the link.</summary>
    public DateTimeOffset NoticesStartedAt { get; init; }
    /// <summary>The plan's captured waiting duration, never the current global setting.</summary>
    public int NoticeDays { get; init; }
    /// <summary>The sole captured recipient.</summary>
    public string PersonId { get; init; } = "";
    /// <summary>The captured recipient privacy and preference fingerprint.</summary>
    public string PreferenceFingerprint { get; init; } = "";
    /// <summary>The frozen plan name already disclosed in the email.</summary>
    public string PlanName { get; init; } = "";
    /// <summary>The full frozen authorized item count.</summary>
    public int TotalItems { get; init; }
    /// <summary>Each frozen item requires at least one currently usable alternative library grant.</summary>
    public string[][] LibraryAccessRequirements { get; init; } = [];
    /// <summary>The frozen report guidance.</summary>
    public string[] Warnings { get; init; } = [];
}
