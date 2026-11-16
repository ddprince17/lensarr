using System.Text.Json.Serialization;

namespace DavidHome.Lensarr.Models;

/// <summary>The canonical person represented by these statistics.</summary>
public record Person : Entity
{
    /// <summary>Whether this retained profile has only known system identities and no real linked account.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsSystemIdentity { get; set; }
    /// <summary>The latest loss of verified personal identity; older captured notice revisions remain invalid after restoration.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public DateTimeOffset? SystemIdentityInvalidatedAt { get; set; }
    /// <summary>The display name shown to the administrator or recipient.</summary>
    public string Name { get; set; } = "";
    /// <summary>The reviewed or provider-reported email address; reports require an explicit recipient mapping.</summary>
    public string? Email { get; set; }
    /// <summary>Whether an administrator saved this name, preventing provider imports from replacing it.</summary>
    public bool NameOverridden { get; set; }
    /// <summary>Whether an administrator saved or cleared this email, preventing provider imports from replacing it.</summary>
    public bool EmailOverridden { get; set; }
    /// <summary>Confirmed connection-qualified library keys; an explicit wildcard permits all libraries.</summary>
    public string[] AllowedLibraryIds { get; set; } = [];
    /// <summary>Whether this person is configured to receive planned-removal notices.</summary>
    public bool ReportEnabled { get; set; }
    /// <summary>Whether an administrator reviewed this person&apos;s report content entitlements.</summary>
    public bool LibraryAccessConfirmed { get; set; }
    /// <summary>The canonical destination person identifier, or null for an unmerged person.</summary>
    public string? MergedIntoId { get; set; }
}
