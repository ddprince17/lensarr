namespace DavidHome.Lensarr.Models;

/// <summary>Admin-only current facts for one unchanged captured recipient.</summary>
/// <param name="PersonId">The captured identity.</param>
/// <param name="Name">The current display label.</param>
/// <param name="Reason">A stable eligibility or exclusion reason, without provider secrets.</param>
/// <param name="AccessChangedAt">The recorded access epoch, which does not establish historical withdrawal.</param>
/// <param name="AuthorizedItems">Currently authorized frozen selections.</param>
/// <param name="TotalItems">All pending frozen selections.</param>
public sealed record NoticeRecipientReviewEntry(string PersonId, string Name, string Reason, DateTimeOffset? AccessChangedAt,
    int AuthorizedItems, int TotalItems);
