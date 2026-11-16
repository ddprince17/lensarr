using System.Text.Json.Serialization;

namespace DavidHome.Lensarr.Models;

/// <summary>A provider account linked to a canonical person, with available directory metadata.</summary>
public record ExternalUser : Entity
{
    /// <summary>The source connection identifier that scopes upstream identities.</summary>
    public string ConnectionId { get; set; } = "";
    /// <summary>The identifier supplied by the source provider, scoped by connection.</summary>
    public string ExternalId { get; set; } = "";
    /// <summary>The canonical person identifier, resolved through reviewed merge links.</summary>
    public string PersonId { get; set; } = "";
    /// <summary>Whether an administrator explicitly moved or detached this account, preventing automatic re-merging.</summary>
    public bool PersonLinkOverridden { get; set; }
    /// <summary>The display name shown to the administrator or recipient.</summary>
    public string Name { get; set; } = "";
    /// <summary>The reviewed or provider-reported email address; reports require an explicit recipient mapping.</summary>
    public string? Email { get; set; }
    /// <summary>The provider's avatar location and optional image revision.</summary>
    public ArtworkReference? Avatar { get; set; }
    /// <summary>The locally cached account image, retained independently of person-link adjustments.</summary>
    public CachedImage? AvatarImage { get; set; }
    /// <summary>Whether the provider supplied a usable account name or an authenticated directory identity.</summary>
    public bool IdentityResolved { get; set; } = true;
    /// <summary>Whether a documented provider placeholder was reconciled without personal attribution.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsSystemIdentity { get; set; }
    /// <summary>The retained original profile association, used only to classify profiles, never for attribution or access.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? SystemProfileId { get; set; }
    /// <summary>The verified cloud account identifier, which can differ from Plex's local owner identifier of one.</summary>
    public string? ProviderAccountId { get; set; }
    /// <summary>Whether Plex identifies this account as a managed profile without its own sign-in.</summary>
    public bool IsManaged { get; set; }
    /// <summary>An upstream media-server user identifier only when the provider supplies a verified association.</summary>
    public string? MediaServerUserId { get; set; }
    /// <summary>Provider-reported account creation time, when available.</summary>
    public DateTimeOffset? JoinedAt { get; set; }
}
