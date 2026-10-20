namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>A nested metadata expression or a compatible legacy any/all rule.</summary>
public record MetadataRule
{
    /// <summary>The nested AND/OR expression; when supplied, legacy condition arrays must be empty.</summary>
    public MetadataCondition? Expression { get; set; }
    /// <summary>The legacy operator across populated arrays: any is OR, all is AND; legacy kinds always restrict.</summary>
    public string Match { get; set; } = "any";
    /// <summary>Genre metadata values; populated values in this group match by OR.</summary>
    public string[] Genres { get; set; } = [];
    /// <summary>Tag metadata values; populated values in this group match by OR.</summary>
    public string[] Tags { get; set; } = [];
    /// <summary>Collection metadata values; populated values in this group match by OR.</summary>
    public string[] Collections { get; set; } = [];
    /// <summary>Content certification values supported by local metadata.</summary>
    public string[] Ratings { get; set; } = [];
    /// <summary>Selected library identifiers; an empty selection means all applicable libraries.</summary>
    public string[] LibraryIds { get; set; } = [];
    /// <summary>Applicable media kinds; cleanup only supports movies and whole series.</summary>
    public MediaKind[] Kinds { get; set; } = [];
}
