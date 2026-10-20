using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Integrations.Wizarr;

/// <summary>Imports Wizarr membership and invitation data for explicit person linking.</summary>
/// <param name="http">Bounded provider HTTP transport with configured authentication.</param>
public sealed class WizarrConnector(PlatformHttp http) : PlatformConnector(http)
{
    /// <inheritdoc />
    public override ProviderKind Kind => ProviderKind.Wizarr;

    /// <inheritdoc />
    public override async Task<ProbeResult> ProbeAsync(Connection c, CancellationToken ct)
    {
        await Http.GetAsync<WizarrStatus>(c, "api/status", ct).ConfigureAwait(false);
        return new ProbeResult(c.BaseUrl.TrimEnd('/').ToLowerInvariant(), null, [],
            ["Wizarr contributes membership and invitation metrics. Its documented API does not expose playback history or stable media-server user IDs; review account links manually."]);
    }

    /// <inheritdoc />
    public override async Task<ConnectorSnapshot> ReadAsync(Connection c, DateTimeOffset? since, CancellationToken ct)
    {
        var probe = await ProbeAsync(c, ct).ConfigureAwait(false);
        var status = await Http.GetAsync<WizarrStatus>(c, "api/status", ct).ConfigureAwait(false);
        using var users = await Http.GetAsync(c, "api/users", ct).ConfigureAwait(false);
        using var invites = await Http.GetAsync(c, "api/invitations", ct).ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        var members = users.RootElement.Array("users").Select(x =>
        {
            var id = x.RequiredId("id");
            var expires = x.Date("expires");
            return new ExternalUser
            {
                Id = Id(c.Id, id),
                ConnectionId = c.Id,
                ExternalId = id,
                Name = x.Text("username"),
                Email = x.Text("email") is { Length: > 0 } email ? email : null,
                Avatar = ArtworkReference.From(x.Text("photo")),
                JoinedAt = x.Date("created_at"),
                ExpiresAt = expires,
                MembershipStatus = expires <= now ? "expired" : "active"
            };
        }).ToList();
        return new ConnectorSnapshot
        {
            Probe = probe,
            Users = members,
            Warnings = probe.Warnings,
            Community = new CommunitySnapshot
            {
                Id = Id(c.Id, "community"),
                ConnectionId = c.Id,
                ObservedAt = now,
                Members = status.Users,
                Invitations = status.Invites,
                PendingInvitations = status.Pending,
                ExpiredInvitations = status.Expired,
                AcceptedInvitations = invites.RootElement.Array("invitations").Count(x => x.Text("status") == "used"),
                ExpiringMembers = members.Count(x => x.ExpiresAt > now && x.ExpiresAt <= now.AddDays(30))
            }
        };
    }
}
