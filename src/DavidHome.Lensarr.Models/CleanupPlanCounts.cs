namespace DavidHome.Lensarr.Models;

/// <summary>Server totals across every cleanup-plan page and search.</summary>
public sealed record CleanupPlanCounts(int Active, int History, int Ready, int Cancelled, int Completed, int Uncertain, int PendingKeepRequests = 0);
