namespace DavidHome.MediaLibrary.Reporting.PlexSetup;

internal sealed class PlexSetupSession(string connectionId, string clientIdentifier, long pinId, string pinCode, DateTimeOffset expiresAt)
{
    internal string Id { get; } = Guid.NewGuid().ToString("N");
    internal string ConnectionId { get; } = connectionId;
    internal string ClientIdentifier { get; } = clientIdentifier;
    internal long PinId { get; } = pinId;
    internal string PinCode { get; } = pinCode;
    internal DateTimeOffset ExpiresAt { get; } = expiresAt;
    internal string? AccountTokenCiphertext { get; set; }
    internal PlexSetupServer[]? Servers { get; set; }
    internal int Checking;
}
