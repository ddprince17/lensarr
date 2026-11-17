namespace DavidHome.Lensarr.Models;

/// <summary>A bounded acceptance page plus current-plan totals, unaffected by the page's search filter.</summary>
public sealed record NoticeDeliveryPage(NoticeDeliveryRow[] Items, bool HasMore, string? NextCursor, int PageSize, NoticeDeliverySummary? Summary);
