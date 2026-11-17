namespace DavidHome.Lensarr.Api;

/// <summary>Confirms the exact displayed recipient review; contains no editable recipients or scopes.</summary>
public sealed record NoticeRecipientReviewInput
{
    /// <summary>The plan revision displayed to the administrator.</summary>
    public int Revision { get; init; }
    /// <summary>The opaque proof of the displayed current facts.</summary>
    public string Fingerprint { get; init; } = "";
}
