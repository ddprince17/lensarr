namespace DavidHome.Lensarr.Models;

/// <summary>An authorized request to preserve an exact planned scope; pending requests block overlapping deletion.</summary>
public record KeepRequest : Entity
{
    /// <summary>The stable cleanup plan identifier.</summary>
    public string BatchId { get; set; } = "";
    /// <summary>The stable logical-title identifier, resolved through retained aliases.</summary>
    public string ItemKey { get; set; } = "";
    /// <summary>The canonical person identifier, resolved through reviewed merge links.</summary>
    public string PersonId { get; set; } = "";
    /// <summary>The reviewed removal or preservation justification.</summary>
    public string Reason { get; set; } = "";
    /// <summary>The persisted workflow or provider-request state.</summary>
    public string Status { get; set; } = "pending";
    /// <summary>The timestamp when this document or plan was created.</summary>
    public DateTimeOffset CreatedAt { get; set; }
}
