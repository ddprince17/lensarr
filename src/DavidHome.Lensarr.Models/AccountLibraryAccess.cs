namespace DavidHome.Lensarr.Models;

/// <summary>Canonical provider permission evidence for one connection-scoped real account.</summary>
public record AccountLibraryAccess : Entity
{
    /// <summary>The configured media-server connection supplying this evidence.</summary>
    public string ConnectionId { get; set; } = "";
    /// <summary>The exact local provider account identifier, never inferred from a display name.</summary>
    public string ExternalId { get; set; } = "";
    /// <summary>The stable server identity observed alongside these permissions.</summary>
    public string ServerIdentity { get; set; } = "";
    /// <summary>Whether the latest response contains complete usable or explicitly denied permissions.</summary>
    public LibraryAccessStatus Status { get; set; }
    /// <summary>The structured completeness or restriction explanation.</summary>
    public LibraryAccessReason Reason { get; set; } = LibraryAccessReason.IncompletePolicy;
    /// <summary>The latest sanitized account-specific parsing or catalog-validation explanation.</summary>
    public LibraryAccessDiagnostic? Diagnostic { get; set; }
    /// <summary>The last authoritative decision, retained across a transient unknown observation.</summary>
    public LibraryAccessStatus? LastVerifiedStatus { get; set; }
    /// <summary>The last authoritative restriction reason, never erased by a temporary API failure.</summary>
    public LibraryAccessReason? LastVerifiedReason { get; set; }
    /// <summary>Provider library identifiers scoped strictly to this connection.</summary>
    public string[] LibraryIds { get; set; } = [];
    /// <summary>The last permission observation, set by the canonical import clock.</summary>
    public DateTimeOffset? ObservedAt { get; set; }
    /// <summary>The last complete permission verification, retained across transient unknown responses.</summary>
    public DateTimeOffset? VerifiedAt { get; set; }
}
