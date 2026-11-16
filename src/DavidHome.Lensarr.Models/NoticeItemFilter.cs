namespace DavidHome.Lensarr.Models;

/// <summary>A presentation filter over one recipient's already authorized frozen notice.</summary>
public enum NoticeItemFilter
{
    /// <summary>Every entry in the captured recipient notice.</summary>
    All,
    /// <summary>The captured related-to-your-requests section.</summary>
    Related,
    /// <summary>The captured other-planned-items section, including explicitly unknown matching detail.</summary>
    Other
}
