namespace DavidHome.Lensarr.Models;

/// <summary>Protected paging state bound to one capability and normalized search.</summary>
/// <param name="GrantId">The capability hash.</param>
/// <param name="Search">The normalized global search.</param>
/// <param name="After">The last displayed frozen position.</param>
/// <param name="Seen">The number already displayed in this search.</param>
public sealed record PublicNoticeCursor(string GrantId, string Search, int After, int Seen)
{
    /// <summary>The exact frozen-section filter bound to this continuation.</summary>
    public NoticeItemFilter Filter { get; init; }
}
