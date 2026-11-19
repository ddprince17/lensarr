using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

internal static class CleanupDraftFixture
{
    internal static async Task<(string[] Keys, Dictionary<string, string> Fingerprints)> SeedAsync(TestFixture fixture, int historyCount = 2000)
    {
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex") with { ServerIdentity = "isolated" });
        SourceItem Movie(int index) => fixture.Movie("plex", "movie-" + index, "movie-" + index) with
        {
            Title = "Movie " + index,
            Files = [new("/movies/movie-" + index + ".mkv", 1000)]
        };
        var movies = Enumerable.Range(0, 400).Select(Movie).ToArray();
        var parents = Enumerable.Range(0, 41).Select(index => Movie(1000 + index) with
        {
            Kind = MediaKind.Series,
            Files = []
        }).ToArray();
        var episodes = parents.SelectMany((parent, index) => Enumerable.Range(1, index == 40 ? 18 : 22).Select(number => parent with
        {
            Id = parent.Id + "-episode-" + number,
            ExternalId = parent.ExternalId + "-episode-" + number,
            Kind = MediaKind.Episode,
            SeriesExternalId = parent.ExternalId,
            SeasonNumber = 1,
            EpisodeNumber = number,
            ItemDeletionVerified = true,
            Files = [new("/movies/" + parent.ExternalId + "/" + number + ".mkv", 1000)]
        })).ToArray();
        await fixture.SeedAsync([.. movies, .. parents, .. episodes, Movie(9999)]);
        await fixture.Store.WriteManyAsync(Enumerable.Range(0, historyCount).Select(index => new PlayEvent
        {
            Id = "history-" + index,
            ConnectionId = "plex",
            MediaServerConnectionId = "plex",
            ExternalItemId = "movie-9999",
            ExternalEventId = "history-" + index,
            ExternalUserId = "viewer",
            StartedAt = fixture.Now.AddDays(-5).AddSeconds(index),
            ActiveSeconds = 60,
            Evidence = EvidenceKind.DetailedSession
        }));
        var catalog = await fixture.Catalog.ReadCatalogAsync();
        var keys = catalog.Titles.Where(title => !title.Sources.Any(source => source.ExternalId == "movie-9999")).Select(title => title.Key).ToArray();
        var fingerprints = keys.ToDictionary(key => key, key => CleanupScopes.Resolve(catalog, key).Fingerprint);
        return (keys, fingerprints);
    }
}
