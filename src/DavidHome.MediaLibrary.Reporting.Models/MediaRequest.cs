namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>A Seerr request with requester, media identity and season or edition context.</summary>
public record MediaRequest : Entity
{
    /// <summary>The source connection identifier that scopes upstream identities.</summary>
    public string ConnectionId { get; set; } = "";
    /// <summary>The identifier supplied by the source provider, scoped by connection.</summary>
    public string ExternalId { get; set; } = "";
    /// <summary>The provider account identifier, scoped by its source connection.</summary>
    public string ExternalUserId { get; set; } = "";
    /// <summary>The catalog media kind.</summary>
    public MediaKind Kind { get; set; }
    /// <summary>The media-kind-scoped TMDB catalog identifier.</summary>
    public string? TmdbId { get; set; }
    /// <summary>The TVDB series identifier, when supplied by the request provider.</summary>
    public string? TvdbId { get; set; }
    /// <summary>Explicitly requested season numbers, retained as whole-series report context.</summary>
    public int[] Seasons { get; set; } = [];
    /// <summary>Whether the request concerns the 4K edition.</summary>
    public bool Is4K { get; set; }
    /// <summary>The persisted workflow or provider-request state.</summary>
    public string Status { get; set; } = "";
    /// <summary>The provider-reported request creation time.</summary>
    public DateTimeOffset? RequestedAt { get; set; }
}
