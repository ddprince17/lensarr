namespace DavidHome.Lensarr.Models;

/// <summary>One recipient-owned frozen position after an atomic bulk keep request.</summary>
/// <param name="Position">The original frozen ordinal, never a new title or person authority.</param>
/// <param name="Status">Pending, accepted, declined or reviewRequired.</param>
/// <param name="CreatedAt">The original request time, preserved for existing requests.</param>
/// <param name="AlreadySubmitted">Whether this request already existed and was left unchanged.</param>
public sealed record PublicKeepBulkItem(int Position, string Status, DateTimeOffset CreatedAt, bool AlreadySubmitted);
