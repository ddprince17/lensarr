using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.ViewModels;

/// <summary>The entitled notice and validated link supplied to the standalone Razor report.</summary>
/// <param name="Report">The recipient's entitled requested and other planned removal entries.</param>
/// <param name="KeepRequestUrl">An HTTP(S) preservation link without embedded credentials, or null when unavailable.</param>
public sealed record RemovalNoticeViewModel(RecipientReport Report, string? KeepRequestUrl);
