namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>Locally available metadata values that constrain rule interpretation and validation.</summary>
/// <param name="Genres">Genre metadata values; populated values in this group match by OR.</param>
/// <param name="Tags">Tag metadata values; populated values in this group match by OR.</param>
/// <param name="Collections">Collection metadata values; populated values in this group match by OR.</param>
/// <param name="Ratings">Content certification values supported by local metadata.</param>
/// <param name="LibraryIds">Selected library identifiers; an empty selection means all applicable libraries.</param>
public record RuleVocabulary(
    string[] Genres,
    string[] Tags,
    string[] Collections,
    string[] Ratings,
    string[] LibraryIds)
{
    /// <summary>Readable imported library names indexed by their stable connection-scoped identifiers.</summary>
    public Dictionary<string, string> LibraryNames { get; init; } = [];
}
