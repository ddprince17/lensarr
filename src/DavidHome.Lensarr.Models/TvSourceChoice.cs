namespace DavidHome.Lensarr.Models;

/// <summary>A deferred source-copy choice for TV history, without inventory, hashes or selection proof.</summary>
/// <param name="SourceItemId">The exact indexed catalog source identity.</param>
/// <param name="ConnectionId">The media-server connection identity.</param>
/// <param name="ConnectionName">The configured label; HTTP redacts it to the provider name for viewers.</param>
/// <param name="Provider">The source media-server platform.</param>
/// <param name="LibraryId">The provider-scoped library identity.</param>
/// <param name="LibraryName">The source library label.</param>
/// <param name="Title">The actual imported episode title.</param>
/// <param name="SeasonNumber">The actual season; zero is Specials and null is unknown.</param>
/// <param name="EpisodeNumber">The imported episode coordinate, if known.</param>
public sealed record TvSourceChoice(string SourceItemId, string ConnectionId, string ConnectionName, ProviderKind Provider,
    string LibraryId, string LibraryName, string Title, int? SeasonNumber, int? EpisodeNumber);
