namespace DavidHome.Lensarr.Models;

/// <summary>One reviewed failed recipient, without any private mail or capability material.</summary>
/// <param name="Id">The exact captured delivery key.</param>
/// <param name="RecipientName">The current or safely captured display name.</param>
/// <param name="Recipient">The original captured destination.</param>
/// <param name="CanRetry">Whether current checks permit a new bounded automatic cycle.</param>
/// <param name="Reason">Actionable safe guidance when retry is unavailable.</param>
public sealed record NoticeRetryItem(string Id, string RecipientName, string Recipient, bool CanRetry, string? Reason);
