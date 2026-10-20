namespace DavidHome.MediaLibrary.Reporting.Models;

/// <summary>A verified server identity, optional version, discoverable libraries and warnings.</summary>
/// <param name="ServerIdentity">The probed stable upstream server identity used to reject duplicate or replaced servers.</param>
/// <param name="Version">The provider-reported software version when available.</param>
/// <param name="Libraries">Applicable libraries discovered by the provider probe.</param>
/// <param name="Warnings">Missing capabilities or incomplete evidence that require administrator review.</param>
public record ProbeResult(
    string ServerIdentity,
    string? Version,
    LibraryInfo[] Libraries,
    string[] Warnings);
