namespace DavidHome.Lensarr.Models;

/// <summary>Whitelisted notice preparation metadata; never derived from provider text.</summary>
public enum NoticePreparationAction
{
    /// <summary>The supported administrator action.</summary>
    ReviewRecipients,
    /// <summary>The supported administrator action.</summary>
    OpenPeople,
    /// <summary>The supported administrator action.</summary>
    OpenSettings,
    /// <summary>The supported administrator action.</summary>
    RefreshPlan,
    /// <summary>The supported administrator action.</summary>
    ReviewDeliveries,
    /// <summary>The supported administrator action.</summary>
    OpenCleanup
}
