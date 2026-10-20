namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>Library title metadata allowed in an administrator-requested AI title-selection prompt.</summary>
/// <param name="Key">The local canonical key; transport adapters may replace it with a request-local index.</param>
/// <param name="Title">The catalog title.</param>
/// <param name="Kind">Movie or whole series.</param>
/// <param name="Year">The release year when known.</param>
/// <param name="Genres">Imported genres.</param>
/// <param name="Tags">Imported labels.</param>
/// <param name="Collections">Imported collections.</param>
/// <param name="Ratings">Imported content certifications.</param>
public sealed record TitleSelectionCandidate(string Key, string Title, MediaKind Kind, int? Year,
    string[] Genres, string[] Tags, string[] Collections, string[] Ratings);
