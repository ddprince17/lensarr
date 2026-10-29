namespace DavidHome.Lensarr.Models;

/// <summary>One reviewed provider operation, with a persisted intent and honest outcome.</summary>
public sealed record CleanupAction
{
    /// <summary>Delete or unmonitor.</summary>
    public string Kind { get; init; } = "";
    /// <summary>The exact configured connection receiving this operation.</summary>
    public string ConnectionId { get; init; } = "";
    /// <summary>The connection name shown during final review.</summary>
    public string ConnectionName { get; init; } = "";
    /// <summary>The adapter family receiving this operation.</summary>
    public ProviderKind Provider { get; init; }
    /// <summary>The source inventory owner supplied to the adapter.</summary>
    public string SourceItemId { get; init; } = "";
    /// <summary>A hash of the exact destination and relevant configuration, without exposing credentials.</summary>
    public string ConfigurationStamp { get; init; } = "";
    /// <summary>Pending, uncertain, succeeded or skipped.</summary>
    public string Status { get; set; } = "pending";
    /// <summary>When the provider operation was claimed before the network request.</summary>
    public DateTimeOffset? AttemptedAt { get; set; }
    /// <summary>The credential-safe outcome of this exact operation.</summary>
    public string? Result { get; set; }
}
