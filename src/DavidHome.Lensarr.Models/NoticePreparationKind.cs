namespace DavidHome.Lensarr.Models;

/// <summary>Whitelisted notice preparation metadata; never derived from provider text.</summary>
public enum NoticePreparationKind
{
    /// <summary>Only an explicit current-recipient review can resolve this conflict.</summary>
    RecipientReview,
    /// <summary>The current recipient has a blocker that review cannot bypass.</summary>
    RecipientBlocked,
    /// <summary>The plan, configuration, frozen selection or delivery snapshot changed.</summary>
    PreparationConflict
}
