namespace DavidHome.Lensarr.Models;

/// <summary>Fixed non-secret explanations for incomplete account-level permission evidence.</summary>
public enum LibraryAccessDiagnosticCode
{
    /// <summary>The server share still has an explicit pending invitation.</summary>
    PendingInvitation,
    /// <summary>The matching account policy was absent.</summary>
    MissingPolicy,
    /// <summary>Required fields were absent from every authoritative policy view.</summary>
    MissingFields,
    /// <summary>An explicit policy value was not supported.</summary>
    InvalidValue,
    /// <summary>Authoritative policy views disagreed.</summary>
    ConflictingValue,
    /// <summary>The returned server identity did not match the ownership-verified server.</summary>
    ServerMismatch,
    /// <summary>Content restrictions cannot be represented as whole-library access.</summary>
    ContentRestriction,
    /// <summary>A managed-account policy did not provide complete restriction evidence.</summary>
    UnsupportedManagedPolicy,
    /// <summary>A section key or explicit shared flag was invalid.</summary>
    InvalidSection,
    /// <summary>An explicit selected-library policy contained no section evidence.</summary>
    MissingSections,
    /// <summary>The share referred to sections outside the supported imported catalog.</summary>
    SectionsOutsideCatalog,
    /// <summary>The shared account was not resolved in the authoritative account directory.</summary>
    MissingDirectoryAccount,
    /// <summary>The authoritative directory could not be read during this sync.</summary>
    ProviderUnavailable
}
