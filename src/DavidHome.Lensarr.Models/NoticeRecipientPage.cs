namespace DavidHome.Lensarr.Models;

/// <summary>One authoritative captured-recipient page, preserving authorized preview detail when available.</summary>
public sealed record NoticeRecipientPage(NoticeRecipientStatus[] Items, bool HasMore, string? NextCursor, int PageSize,
    NoticeRecipientSummary Summary);
