namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>A stable logical title grouping with aliases retained through reconciliation.</summary>
public record ContentIdentity : Entity
{
    /// <summary>The catalog media kind.</summary>
    public MediaKind Kind { get; set; }
    /// <summary>The stable source documents represented by this logical title or approved target.</summary>
    public string[] SourceItemIds { get; set; } = [];
    /// <summary>Previous logical-title identifiers retained so saved exceptions survive reconciliation.</summary>
    public string[] Aliases { get; set; } = [];
    /// <summary>The timestamp when this document or plan was created.</summary>
    public DateTimeOffset CreatedAt { get; set; }
}
