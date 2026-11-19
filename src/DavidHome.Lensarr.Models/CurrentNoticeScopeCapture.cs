namespace DavidHome.Lensarr.Models;

/// <summary>Current exact-recipient scope captured only for a newly prepared notice; it is not an administrator approval.</summary>
public sealed record CurrentNoticeScopeCapture
{
    /// <summary>The unchanged notice plan.</summary>
    public string BatchId { get; init; } = "";
    /// <summary>The unchanged notice revision.</summary>
    public int Revision { get; init; }
    /// <summary>The exact canonical recipient at preparation time.</summary>
    public string PersonId { get; init; } = "";
    /// <summary>The original notice-stage generation.</summary>
    public DateTimeOffset? NoticesStartedAt { get; init; }
    /// <summary>The original captured waiting duration.</summary>
    public int NoticeDays { get; init; }
    /// <summary>The raw current preference fingerprint.</summary>
    public string PreferenceFingerprint { get; init; } = "";
    /// <summary>The exact current privacy epoch.</summary>
    public DateTimeOffset? PrivacyEpoch { get; init; }
    /// <summary>The exact current identity epoch.</summary>
    public DateTimeOffset? IdentityEpoch { get; init; }
    /// <summary>The complete immutable frozen selected identity and asset binding.</summary>
    public string SelectionHash { get; init; } = "";
    /// <summary>The complete qualified permission-scope and frozen-asset binding.</summary>
    public string ScopeHash { get; init; } = "";
    /// <summary>The exact plan-wide qualified permission alternatives used to calculate the scope binding.</summary>
    public string[][] QualifiedScopeRequirements { get; init; } = [];
    /// <summary>When this exact current scope was captured.</summary>
    public DateTimeOffset CapturedAt { get; init; }
    /// <summary>The earliest time any required selected library permission becomes stale.</summary>
    public DateTimeOffset? ValidUntil { get; init; }
}
