namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>Wizarr-scoped membership and invitation totals that never contribute to playback.</summary>
public record CommunitySnapshot : Entity
{
    /// <summary>The source connection identifier that scopes upstream identities.</summary>
    public string ConnectionId { get; set; } = "";
    /// <summary>The Wizarr invitation total; it is not a cross-provider person or playback count.</summary>
    public int? Invitations { get; set; }
    /// <summary>The Wizarr invitation count with accepted/used status.</summary>
    public int? AcceptedInvitations { get; set; }
    /// <summary>The Wizarr-scoped member account count, independent of canonical active viewers.</summary>
    public int? Members { get; set; }
    /// <summary>Wizarr memberships that expire within the next thirty days.</summary>
    public int? ExpiringMembers { get; set; }
    /// <summary>The Wizarr-reported pending invitation count.</summary>
    public int? PendingInvitations { get; set; }
    /// <summary>The Wizarr-reported expired invitation count.</summary>
    public int? ExpiredInvitations { get; set; }
    /// <summary>The timestamp when this provider snapshot or counter was observed.</summary>
    public DateTimeOffset ObservedAt { get; set; }
}
