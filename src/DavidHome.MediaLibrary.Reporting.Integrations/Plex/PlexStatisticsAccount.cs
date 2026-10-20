using System.Text.Json.Serialization;

namespace DavidHome.MediaLibrary.Reporting.Integrations.Plex;

/// <summary>The optional account names accompanying Plex media statistics.</summary>
[JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
internal sealed record PlexStatisticsAccount
{
    /// <summary>The provider account identifier.</summary>
    public long Id { get; init; }
    /// <summary>The optional display name visible to the server owner.</summary>
    public string? Name { get; init; }
}
