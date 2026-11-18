namespace DavidHome.Lensarr.Models;

/// <summary>A bounded coherent approval/revocation set for one captured plan; it is not fallback authority.</summary>
public sealed record NoticeRecipientAcknowledgements(NoticeRecipientAcknowledgement[] Items, string[] RevokedIds);
