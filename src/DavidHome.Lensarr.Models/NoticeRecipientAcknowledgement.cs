namespace DavidHome.Lensarr.Models;

/// <summary>An immutable administrator approval of current facts for one never-notified captured recipient.</summary>
public sealed record NoticeRecipientAcknowledgement : Entity
{
    /// <summary>The exact original plan.</summary>
    public string BatchId { get; init; } = "";
    /// <summary>The unchanged notice revision.</summary>
    public int Revision { get; init; }
    /// <summary>The original captured recipient.</summary>
    public string PersonId { get; init; } = "";
    /// <summary>The original captured notice generation, never a new wait.</summary>
    public DateTimeOffset CapturedAt { get; init; }
    /// <summary>The original captured waiting duration.</summary>
    public int NoticeDays { get; init; }
    /// <summary>The complete raw canonical privacy fingerprint approved explicitly.</summary>
    public string PreferenceFingerprint { get; init; } = "";
    /// <summary>The exact privacy epoch, independently compared even if a fingerprint were reused.</summary>
    public DateTimeOffset? PrivacyEpoch { get; init; }
    /// <summary>The exact identity epoch; approval never bypasses identity invalidation.</summary>
    public DateTimeOffset? IdentityEpoch { get; init; }
    /// <summary>A separate hash of the unchanged original selected identities and complete physical assets.</summary>
    public string SelectionHash { get; init; } = "";
    /// <summary>A domain-separated hash of original frozen assets and qualified scope alternatives.</summary>
    public string ScopeHash { get; init; } = "";
    /// <summary>The explicit administrator confirmation time.</summary>
    public DateTimeOffset ApprovedAt { get; init; }
    /// <summary>The authenticated administrator identifier.</summary>
    public string Actor { get; init; } = "";
}
