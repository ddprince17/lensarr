using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Core;

/// <summary>Request-local relationship indexes; no mutable imported data is cached between reporting requests.</summary>
internal sealed class AnalyticsIndex
{
    internal Dictionary<(string ConnectionId, string ExternalId), string> People { get; }
    private readonly Dictionary<(string ConnectionId, string ExternalId), string?> itemTitles;
    private readonly Dictionary<string, string> retainedItemTitles;
    internal Dictionary<string, CatalogTitle> Titles { get; }
    internal PlayEvent[] Events { get; }

    internal AnalyticsIndex(LibrarySnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        People = AnalyticsService.AccountPersonMap(snapshot);
        Titles = snapshot.Titles.ToDictionary(title => title.Key);
        retainedItemTitles = AnalyticsService.ItemTitleMap(snapshot);
        itemTitles = snapshot.Sources.ToDictionary(source => (source.ConnectionId, source.ExternalId),
            source => retainedItemTitles.GetValueOrDefault(Identity.For(source.ConnectionId, source.ExternalId)));
        Events = AnalyticsService.SelectEvents(snapshot);
    }

    internal string? PersonFor(PlayEvent play) => People.GetValueOrDefault((play.ConnectionId, play.ExternalUserId));
    internal string? PersonFor(UsageCounter counter) => People.GetValueOrDefault((counter.ConnectionId, counter.ExternalUserId));
    internal string? TitleFor(PlayEvent play) => play.ContentIdentityMismatch ? null : TitleFor(play.MediaServerConnectionId, play.ExternalItemId);
    internal string? TitleFor(UsageCounter counter) => TitleFor(counter.ConnectionId, counter.ExternalItemId);

    private string? TitleFor(string connectionId, string externalId)
    {
        var key = (connectionId, externalId);
        if (!itemTitles.TryGetValue(key, out var title))
        {
            // Retained identity links can outlive source metadata. Resolve each missing source once too.
            title = retainedItemTitles.GetValueOrDefault(Identity.For(connectionId, externalId));
            itemTitles[key] = title;
        }
        return title;
    }
}
