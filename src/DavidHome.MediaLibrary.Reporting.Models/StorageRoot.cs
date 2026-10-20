namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>An administrator assertion that maps a server path prefix to shared storage.</summary>
/// <param name="Prefix">The absolute media-server path prefix asserted by the administrator.</param>
/// <param name="StorageId">The shared physical storage identity assigned to this root.</param>
/// <param name="CaseSensitive">Whether relative paths in this mapping are compared with case sensitivity.</param>
public record StorageRoot(
    string Prefix,
    string StorageId,
    bool CaseSensitive = true);
