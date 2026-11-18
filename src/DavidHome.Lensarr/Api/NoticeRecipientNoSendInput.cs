namespace DavidHome.Lensarr.Api;

/// <summary>Explicit No Send confirmation for one currently reviewed never-notified held obligation.</summary>
public sealed record NoticeRecipientNoSendInput
{
    /// <summary>The exact reviewed plan revision.</summary>
    public int Revision { get; init; }
    /// <summary>The opaque current recipient review fingerprint.</summary>
    public string Fingerprint { get; init; } = "";
    /// <summary>The required administrator explanation; this never means delivery acceptance.</summary>
    public string Reason { get; init; } = "";
}
