using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>An ephemeral queue preparation; only its grant and items are persisted directly.</summary>
/// <param name="Grant">The hash-addressed grant.</param>
/// <param name="Items">The full frozen recipient snapshot.</param>
/// <param name="KeepProof">The optional independent write proof, protected only inside newly prepared mail.</param>
/// <param name="Token">The secret, persisted only inside protected mail.</param>
public sealed record PublicNoticeIssue(PublicNoticeGrant Grant, PublicNoticeItem[] Items, string Token, string? KeepProof = null)
{
    /// <summary>Prevents accidental formatting from exposing the bearer.</summary>
    public override string ToString() => "Private notice issue";
}
