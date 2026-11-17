namespace DavidHome.Lensarr.Models;

/// <summary>Only this recipient's current request state, without person, source or grant identifiers.</summary>
/// <param name="Status">Pending, accepted or declined; an existing decision is never reset.</param>
/// <param name="CreatedAt">The original request time.</param>
/// <param name="AlreadySubmitted">Whether this is an idempotent replay.</param>
public sealed record PublicKeepRequestResult(string Status, DateTimeOffset CreatedAt, bool AlreadySubmitted);
