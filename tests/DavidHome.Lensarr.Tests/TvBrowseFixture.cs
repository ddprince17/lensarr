using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

internal static class TvBrowseFixture
{
    internal static async Task<TvBrowseSeed> SeedAsync(TestFixture fixture, int roots = 3, int episodes = 90, bool mirrors = false, bool unknown = true)
    {
        await fixture.InitializeAsync();
        var connections = mirrors ? new[] { fixture.Connection("plex"), fixture.Connection("jf", ProviderKind.Jellyfin) } : [fixture.Connection("plex")];
        connections = connections.Select(c => c with { ServerIdentity = "synthetic-" + c.Id, EstimateWatchTime = true }).ToArray();
        var parents = Enumerable.Range(0, roots).SelectMany(r => connections.Select(c => fixture.Movie(c.Id, "show-" + r) with
        {
            Kind = MediaKind.Series,
            Title = "Show " + r.ToString("D4"),
            LibraryId = "tv",
            ProviderIds = new() { ["tvdb"] = r.ToString() },
            Files = []
        })).ToArray();
        var leaves = Enumerable.Range(0, roots).SelectMany(r => connections.SelectMany(c => Enumerable.Range(0, episodes).Select(e => fixture.Movie(c.Id, $"show-{r}-ep-{e}") with
        {
            Kind = MediaKind.Episode,
            Title = "Episode " + e.ToString("D4"),
            SeriesExternalId = "show-" + r,
            SeriesTitle = "Show " + r.ToString("D4"),
            LibraryId = "tv",
            SeasonNumber = e / 30,
            EpisodeNumber = e % 30 + 1,
            ItemDeletionVerified = true,
            RuntimeSeconds = 1800,
            ProviderIds = new() { ["tvdb"] = (r * 10000 + e).ToString() },
            ContentGuid = "synthetic-episode-" + r + "-" + e,
            Files = [new($"/movies/show-{r}/{e}.mkv", 1000, null, "media-" + e, "part-" + e)]
        }))).ToArray();
        if (unknown)
        {
            leaves = [.. leaves, fixture.Movie("plex", "unknown-numbering") with
            {
                Kind = MediaKind.Episode,
                Title = "Unknown imported numbering",
                SeriesExternalId = "show-0",
                SeriesTitle = "Show 0000",
                LibraryId = "tv",
                SeasonNumber = null,
                EpisodeNumber = null,
                Files = [new("/movies/show-0/unknown.mkv", 1000)]
            }];
        }
        var identities = Enumerable.Range(0, roots).Select(r => new ContentIdentity
        {
            Id = "series-" + r.ToString("D4"),
            Kind = MediaKind.Series,
            SourceItemIds = parents.Where(p => p.ExternalId == "show-" + r).Select(p => p.Id).ToArray()
        }).ToArray();
        await fixture.Store.CommitAsync(connections.Select(ModelJson.Change).Concat(parents.Select(ModelJson.Change))
            .Concat(leaves.Select(ModelJson.Change)).Concat(identities.Select(ModelJson.Change)));
        return new(identities.Select(i => i.Id).ToArray(), leaves);
    }

    internal static async Task AddUnrelatedHistoryAsync(TestFixture fixture, TvBrowseSeed seed, int people = 50, int items = 60)
    {
        var selected = seed.Episodes.Where(e => e.SeriesExternalId == "show-" + (seed.Roots.Length - 1) && e.ConnectionId == "plex").Take(items).ToArray();
        await fixture.Store.CommitAsync(Enumerable.Range(0, people).Select(p => ModelJson.Change(new Person { Id = "person-" + p, Name = "Viewer " + p }))
            .Concat(Enumerable.Range(0, people).Select(p => ModelJson.Change(new ExternalUser
            {
                Id = "account-" + p,
                ConnectionId = "plex",
                ExternalId = "user-" + p,
                PersonId = "person-" + p,
                Name = "Viewer " + p
            })))
            .Concat(selected.SelectMany(e => Enumerable.Range(0, people).Select(p => ModelJson.Change(new PlayEvent
            {
                Id = e.Id + "-play-" + p,
                ExternalEventId = e.Id + "-play-" + p,
                ConnectionId = "plex",
                MediaServerConnectionId = "plex",
                ExternalItemId = e.ExternalId,
                ExternalUserId = "user-" + p,
                StartedAt = fixture.Now.AddDays(-2),
                ActiveSeconds = 1800,
                Evidence = EvidenceKind.DetailedSession
            })))));
    }
}
