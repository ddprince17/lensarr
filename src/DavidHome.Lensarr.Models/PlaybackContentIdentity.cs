namespace DavidHome.Lensarr.Models;

/// <summary>Content metadata recorded with a playback, independent of reusable server item identifiers.</summary>
public sealed record PlaybackContentIdentity
{
    /// <summary>The historical media kind, which prevents movie and episode identifiers from matching.</summary>
    public MediaKind Kind { get; init; }
    /// <summary>The historical provider GUID, when supplied by the history source.</summary>
    public string? Guid { get; init; }
    /// <summary>The historical movie or episode title.</summary>
    public string Title { get; init; } = "";
    /// <summary>The historical release year, used to distinguish movies with the same title.</summary>
    public int? Year { get; init; }
    /// <summary>The historical parent series title for an episode.</summary>
    public string? SeriesTitle { get; init; }
    /// <summary>The historical season index, including season zero for specials.</summary>
    public int? SeasonNumber { get; init; }
    /// <summary>The historical episode index within its season.</summary>
    public int? EpisodeNumber { get; init; }
}
