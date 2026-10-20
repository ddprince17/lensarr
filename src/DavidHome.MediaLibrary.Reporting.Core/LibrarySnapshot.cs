using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Core;

/// <summary>A coherent in-memory view of catalog sources, people and imported reporting evidence.</summary>
/// <param name="Connections">The enabled and disabled platform connection documents in this snapshot.</param>
/// <param name="Sources">Root movie or series source documents represented by this logical title.</param>
/// <param name="Titles">Reconciled logical movies and series available for reporting.</param>
/// <param name="Users">Provider account documents imported without name-based automatic person matching.</param>
/// <param name="People">Canonical and merged person documents in this snapshot.</param>
/// <param name="Events">Stable detailed, native or observed playback records, separate from provider counters.</param>
/// <param name="Counters">Provider all-time per-user usage snapshots that never add to qualified session counts.</param>
/// <param name="Requests">Provider request documents, which never contribute to viewing statistics.</param>
/// <param name="Protections">The manual and metadata exceptions available for eligibility evaluation.</param>
/// <param name="Identities">Stable logical-title groups and retained aliases from prior reconciliation.</param>
public record LibrarySnapshot(
    Connection[] Connections,
    SourceItem[] Sources,
    CatalogTitle[] Titles,
    ExternalUser[] Users,
    Person[] People,
    PlayEvent[] Events,
    UsageCounter[] Counters,
    MediaRequest[] Requests,
    Protection[] Protections,
    ContentIdentity[] Identities)
{
    /// <summary>Complete server-scoped all-time duration snapshots, separate from individual playback records.</summary>
    public ServerWatchTime[] WatchTimes { get; init; } = [];
}
