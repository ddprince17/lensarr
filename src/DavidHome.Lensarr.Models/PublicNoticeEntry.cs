namespace DavidHome.Lensarr.Models;

/// <summary>A public-safe frozen item without internal source, recipient or grant identifiers.</summary>
/// <param name="Title">The captured title and scope label.</param>
/// <param name="Reason">The planned removal reason.</param>
/// <param name="Requested">Whether it relates to this recipient's requests.</param>
/// <param name="RequestContext">The retained request context.</param>
/// <param name="EpisodeLabels">The exact frozen episode labels.</param>
public sealed record PublicNoticeEntry(string Title, string Reason, bool Requested, string? RequestContext, string[] EpisodeLabels)
{
    /// <summary>The captured request relationship, never inferred again from current requests or display text.</summary>
    public RequestRelationship Relationship { get; init; }
}
