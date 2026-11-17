namespace DavidHome.Lensarr.Models;

/// <summary>Same-transaction private evidence for one frozen keep-request position; never serialized publicly.</summary>
/// <param name="Access">Current capability bindings.</param>
/// <param name="Item">The exact issued frozen entry.</param>
/// <param name="Verified">Whether the original target and current physical/source authorization still match.</param>
public sealed record PublicNoticeKeepItem(PublicNoticeAccess Access, PublicNoticeItem Item, bool Verified);
