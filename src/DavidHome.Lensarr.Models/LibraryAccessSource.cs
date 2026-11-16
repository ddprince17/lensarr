namespace DavidHome.Lensarr.Models;

/// <summary>The non-secret permission status of one current linked account.</summary>
/// <param name="ConnectionId">ConnectionId in the typed library-access contract.</param>
/// <param name="ConnectionName">ConnectionName in the typed library-access contract.</param>
/// <param name="Provider">Provider in the typed library-access contract.</param>
/// <param name="AccountName">AccountName in the typed library-access contract.</param>
/// <param name="Status">Status in the typed library-access contract.</param>
/// <param name="Reason">Reason in the typed library-access contract.</param>
/// <param name="ObservedAt">ObservedAt in the typed library-access contract.</param>
/// <param name="VerifiedAt">VerifiedAt in the typed library-access contract.</param>
public sealed record LibraryAccessSource(string ConnectionId, string ConnectionName, ProviderKind Provider, string AccountName, LibraryAccessStatus Status, LibraryAccessReason Reason, DateTimeOffset? ObservedAt, DateTimeOffset? VerifiedAt)
{
    /// <summary>The latest fixed-field account diagnostic, without provider values or secrets.</summary>
    public LibraryAccessDiagnostic? Diagnostic { get; init; }
    /// <summary>Whether the latest connection sync succeeded independently of permission completeness.</summary>
    public bool SyncSucceeded { get; init; }
    /// <summary>Whether a provider failure is currently recorded for the connection, independently of ACL completeness.</summary>
    public bool SyncFailed { get; init; }
    /// <summary>The last successful normal connection sync, without issuing an upstream request.</summary>
    public DateTimeOffset? LastSuccessfulSync { get; init; }
}
