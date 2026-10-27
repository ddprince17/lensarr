namespace DavidHome.MediaLibrary.Reporting.Security;

/// <summary>The protected boundary of one bounded Identity account listing.</summary>
/// <param name="Name">The last normalized Identity username.</param>
/// <param name="Id">The last Identity user identifier.</param>
/// <param name="Search">The normalized search that produced this page.</param>
/// <param name="PageSize">The page size that produced this page.</param>
public sealed record AccountPagePosition(string Name, string Id, string Search, int PageSize);
