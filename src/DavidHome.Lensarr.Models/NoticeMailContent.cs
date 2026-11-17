namespace DavidHome.Lensarr.Models;

/// <summary>Mail content protected together so its bearer link is never persisted in plaintext.</summary>
/// <param name="Html">The escaped HTML body.</param>
/// <param name="Text">The matching plain-text body.</param>
/// <param name="KeepProof">The optional independent keep proof, never persisted outside this protected envelope.</param>
/// <param name="Token">The optional bearer secret, retained only inside the protected envelope for diagnostic redaction.</param>
public sealed record NoticeMailContent(string Html, string Text, string? Token = null, string? KeepProof = null)
{
    /// <summary>Prevents accidental formatting from exposing private link content.</summary>
    public override string ToString() => "Private notice mail content";
}
