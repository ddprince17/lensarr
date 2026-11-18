namespace DavidHome.Lensarr.Models;

/// <summary>One coherent notice preparation read, limited to captured identities and frozen target inventory; no playback history.</summary>
/// <param name="Batch">The exact captured plan.</param>
/// <param name="Settings">The exact configuration used to render mail.</param>
/// <param name="Deliveries">Existing current-revision envelopes and attempt facts.</param>
/// <param name="Connections">Provider metadata used for matching and source proof.</param>
/// <param name="Sources">Frozen selected sources and required physical closure.</param>
/// <param name="Titles">Canonical target identities and retained aliases.</param>
/// <param name="Accounts">Accounts contributing to captured identities and classification.</param>
/// <param name="People">Captured people and current canonical aliases.</param>
/// <param name="Requests">Only relevant captured-account requests for these targets.</param>
public sealed record NoticeQueueCapture(CleanupBatch Batch, AppSettings Settings, ReportDelivery[] Deliveries,
    Connection[] Connections, SourceItem[] Sources, CatalogTitle[] Titles, ExternalUser[] Accounts, Person[] People, MediaRequest[] Requests)
{
    /// <summary>Only approvals belonging to this exact captured plan and revision.</summary>
    public NoticeRecipientAcknowledgement[] Acknowledgements { get; init; } = [];
    /// <summary>Durably revoked approvals, even if older profile fields were restored.</summary>
    public string[] RevokedAcknowledgementIds { get; init; } = [];
}
