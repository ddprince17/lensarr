using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Tests;

internal static class AnalyticsScalabilityFixture
{
    internal static readonly DateTimeOffset Now = new(2026, 10, 21, 2, 0, 0, TimeSpan.Zero);

    internal static LibrarySnapshot Create(int people = 140, int titles = 250)
    {
        var connections = new[]
        {
            new Connection { Id = "plex", Kind = ProviderKind.Plex, EstimateWatchTime = true, LastSuccessfulSync = Now },
            new Connection { Id = "jf", Kind = ProviderKind.Jellyfin, EstimateWatchTime = true, LastSuccessfulSync = Now }
        };
        var sources = Enumerable.Range(0, titles).SelectMany(title => connections.Select(connection => new SourceItem
        {
            Id = Identity.For(connection.Id, "movie-" + title),
            ConnectionId = connection.Id,
            ExternalId = "movie-" + title,
            Kind = MediaKind.Movie,
            Title = "Movie " + title,
            LibraryId = "movies",
            RuntimeSeconds = 7200
        })).ToArray();
        var catalog = Enumerable.Range(0, titles).Select(title => new CatalogTitle
        {
            Key = "title-" + title,
            Title = "Movie " + title,
            Kind = MediaKind.Movie,
            Sources = sources.Skip(title * 2).Take(2).ToArray(),
            Leaves = sources.Skip(title * 2).Take(2).ToArray()
        }).ToArray();
        var users = Enumerable.Range(0, people).SelectMany(person => connections.Select(connection => new ExternalUser
        {
            Id = Identity.For(connection.Id, "user-" + person),
            ConnectionId = connection.Id,
            ExternalId = "user-" + person,
            PersonId = "person-" + person,
            Name = "Viewer " + person
        })).ToArray();
        var counters = users.SelectMany(user => sources.Where(source => source.ConnectionId == user.ConnectionId).Select((source, title) => new UsageCounter
        {
            Id = Identity.For(user.Id, source.Id),
            ConnectionId = source.ConnectionId,
            ExternalItemId = source.ExternalId,
            ExternalUserId = user.ExternalId,
            PlayCount = title == int.Parse(user.ExternalId[5..]) % titles ? 1 : 0,
            LastPlayedAt = title == int.Parse(user.ExternalId[5..]) % titles ? Now.AddDays(-2) : null
        })).ToArray();
        var events = users.Select(user => new PlayEvent
        {
            Id = user.Id,
            ConnectionId = user.ConnectionId,
            MediaServerConnectionId = user.ConnectionId,
            ExternalItemId = "movie-" + int.Parse(user.ExternalId[5..]) % titles,
            ExternalUserId = user.ExternalId,
            ExternalEventId = user.Id,
            StartedAt = Now.AddDays(-2),
            EndedAt = Now.AddDays(-2).AddMinutes(5),
            ActivityEstimatedSeconds = user.ConnectionId == "jf" ? 300 : null,
            Evidence = EvidenceKind.NativeHistory
        }).ToArray();
        return new LibrarySnapshot(connections, sources, catalog, users,
            Enumerable.Range(0, people).Select(person => new Person { Id = "person-" + person, Name = "Viewer " + person }).ToArray(),
            events, counters, [], [], catalog.Select(title => new ContentIdentity { Id = title.Key, SourceItemIds = title.Sources.Select(source => source.Id).ToArray() }).ToArray());
    }
}
