namespace DavidHome.Lensarr.Models;

/// <summary>One current file reference with exact source provenance, available only to authorized file readers.</summary>
/// <param name="SourceItemId">The exact available catalog source identity.</param>
/// <param name="ConnectionId">The source's media-server connection.</param>
/// <param name="LibraryId">The provider-scoped library.</param>
/// <param name="SeasonNumber">The provider-reported season, including Specials zero.</param>
/// <param name="EpisodeNumber">The provider-reported episode number.</param>
/// <param name="AssetIdentity">An opaque identity for distinct physical-asset comparisons.</param>
/// <param name="File">The authorized physical file reference.</param>
public sealed record TvScopeFile(string SourceItemId, string ConnectionId, string LibraryId, int? SeasonNumber,
    int? EpisodeNumber, string AssetIdentity, MediaFile File);
