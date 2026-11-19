namespace DavidHome.Lensarr.Models;

/// <summary>The explicit reason an unattempted captured notice was excluded instead of sent.</summary>
public enum NoticeExclusionReason
{
    /// <summary>No exclusion was reviewed.</summary>
    None,
    /// <summary>The canonical profile is proven to contain only provider system identities.</summary>
    SystemIdentity,
    /// <summary>The report-enabled human recipient has no usable email address.</summary>
    MissingEmail,
    /// <summary>An explicitly confirmed never-notified obligation excluded by an administrator with an audit reason.</summary>
    AdministratorDecision,
    /// <summary>A first-send recipient was unsafe or unavailable at send time and received no message or capability.</summary>
    CurrentFactsUnavailable
}
