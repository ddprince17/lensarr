namespace DavidHome.Lensarr.Models;

/// <summary>A manual title exception or metadata rule that prevents cleanup while active.</summary>
public record Protection : Entity
{
    /// <summary>Server-only provenance for a rule owned solely by one explicit keep decision.</summary>
    public string? KeepRequestId { get; set; }
    /// <summary>The display name shown to the administrator or recipient.</summary>
    public string Name { get; set; } = "";
    /// <summary>The stable logical-title identifier, resolved through retained aliases.</summary>
    public string? ItemKey { get; set; }
    /// <summary>Explicit logical title keys protected together; legacy ItemKey remains readable.</summary>
    public string[] ItemKeys { get; set; } = [];
    /// <summary>The metadata rule evaluated locally, or null for a manual title exception.</summary>
    public MetadataRule? Rule { get; set; }
    /// <summary>The exception or membership expiry, or null when no expiry is supplied.</summary>
    public DateTimeOffset? ExpiresAt { get; set; }
    /// <summary>The optional administrator exclusion prompt retained for rule review.</summary>
    public string? Prompt { get; set; }
    /// <summary>The account name that created the plan or exception.</summary>
    public string CreatedBy { get; set; } = "";
}
