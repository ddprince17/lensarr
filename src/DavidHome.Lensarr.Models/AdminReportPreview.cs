namespace DavidHome.Lensarr.Models;

/// <summary>An administrator-only report and cached poster identities for its authorized items.</summary>
/// <param name="Report">The unchanged, already-authorized recipient report.</param>
/// <param name="Artwork">Local cached image identities keyed by emitted report item key.</param>
public sealed record AdminReportPreview(RecipientReport Report, IReadOnlyDictionary<string, CachedImage[]> Artwork);
