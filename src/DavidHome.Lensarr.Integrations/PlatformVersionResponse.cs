namespace DavidHome.Lensarr.Integrations;

/// <summary>The version field exposed by Seerr and Servarr status endpoints.</summary>
internal sealed record PlatformVersionResponse(string? Version = null);
