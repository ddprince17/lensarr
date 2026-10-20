namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>One exact metadata predicate or an explicitly parenthesized AND/OR group.</summary>
public sealed record MetadataCondition
{
    /// <summary>The predicate field: genre, tag, collection, rating, library or kind; null for a group.</summary>
    public string? Field { get; set; }
    /// <summary>One exact locally imported value, or movie/series for a kind predicate; null for a group.</summary>
    public string? Value { get; set; }
    /// <summary>The group operator: all for AND or any for OR; null for a predicate.</summary>
    public string? Match { get; set; }
    /// <summary>Ordered child conditions for a group; predicates have no children.</summary>
    public MetadataCondition[] Conditions { get; set; } = [];
}
