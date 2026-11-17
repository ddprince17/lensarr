namespace DavidHome.Lensarr.Models;

/// <summary>The explicitly capped email presentation, separate from the full recipient report.</summary>
/// <param name="Report">Only the items selected for email display.</param>
/// <param name="Shown">The total number displayed across both sections.</param>
/// <param name="Total">The full authorized item count.</param>
/// <param name="FullListUrl">The trusted private recipient link; new nonempty mail carries an independent keep proof.</param>
/// <param name="RequestedTotal">The full related-item count.</param>
/// <param name="OtherTotal">The full other-item count.</param>
/// <param name="Text">The matching plain-text email body.</param>
public sealed record EmailNotice(RecipientReport Report, int Shown, int Total, string? FullListUrl, string Text, int RequestedTotal, int OtherTotal)
{
    /// <summary>Whether this new email includes an independent keep-write capability.</summary>
    public bool KeepRequestsEnabled { get; init; }
    /// <summary>The same private capability opened in the related section, only when that section is truncated.</summary>
    public string? RelatedListUrl { get; init; }
    /// <summary>The same private capability opened in the other section, only when that section is truncated.</summary>
    public string? OtherListUrl { get; init; }
    /// <summary>Prevents accidental formatting from exposing private link content.</summary>
    public override string ToString() => "Private email notice";
}
