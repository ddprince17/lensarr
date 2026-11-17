namespace DavidHome.Lensarr.Models;

/// <summary>An authorized request to preserve an exact planned scope; pending requests block overlapping deletion.</summary>
public record KeepRequest : Entity
{
    /// <summary>The opaque original frozen selection binding for newly created requests.</summary>
    public string? TargetFingerprint { get; set; }
    /// <summary>The captured display name, used only when current identity cannot be resolved.</summary>
    public string CapturedPersonName { get; set; } = "";
    /// <summary>The captured frozen title label.</summary>
    public string CapturedItemTitle { get; set; } = "";
    /// <summary>The optimistic decision version, incremented only by explicit admin decisions.</summary>
    public int DecisionVersion { get; set; }
    /// <summary>The plan revision under which the most recent answer was explicitly reviewed.</summary>
    public int? DecisionPlanRevision { get; set; }
    /// <summary>The most recent explicit administrator decision time.</summary>
    public DateTimeOffset? DecidedAt { get; set; }
    /// <summary>The authenticated deciding administrator.</summary>
    public string? DecidedBy { get; set; }
    /// <summary>The bounded explicit correction reason.</summary>
    public string? DecisionReason { get; set; }
    /// <summary>The exact preservation rule created solely by this decision, if any.</summary>
    public string? DecisionProtectionId { get; set; }
    /// <summary>The complete owned-rule snapshot hash; independent edits prevent automatic undo.</summary>
    public string? DecisionProtectionFingerprint { get; set; }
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
