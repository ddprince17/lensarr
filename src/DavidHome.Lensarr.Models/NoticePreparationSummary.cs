namespace DavidHome.Lensarr.Models;

/// <summary>A compact summary without recipient records; queue eligibility is not deletion authority.</summary>
public sealed record NoticePreparationSummary(int Revision, NoticeRecipientSummary Summary, bool CanQueue, string? Blocker);
