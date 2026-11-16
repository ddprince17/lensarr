using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.ViewModels;

/// <summary>The entitled notice and validated link supplied to the standalone Razor report.</summary>
/// <param name="Report">The recipient's entitled requested and other planned removal entries.</param>
/// <param name="KeepRequestUrl">An HTTP(S) preservation link without embedded credentials, or null when unavailable.</param>
/// <param name="Email">The explicit capped email mode, or null for a full export.</param>
public sealed record RemovalNoticeViewModel(RecipientReport Report, string? KeepRequestUrl, EmailNotice? Email = null);
