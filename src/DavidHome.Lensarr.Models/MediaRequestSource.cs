namespace DavidHome.Lensarr.Models;

/// <summary>Credential-free freshness information for a configured Seerr source.</summary>
/// <param name="ConnectionId">The local source key.</param>
/// <param name="Name">The configured source display name.</param>
/// <param name="LastSuccessfulSync">The last committed import time, or null before the first successful import.</param>
/// <param name="State">The import state; it never proves complete historical request coverage.</param>
public sealed record MediaRequestSource(string ConnectionId, string Name, DateTimeOffset? LastSuccessfulSync, RequestImportState State);
