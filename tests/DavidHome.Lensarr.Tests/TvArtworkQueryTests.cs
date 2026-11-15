using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class TvArtworkQueryTests
{
    [TestMethod]
    public async Task LazyReferenceRevisionChangesUrlButRetainsAssetAndUnchangedReferenceReusesCache()
    {
        await using var fixture = new TestFixture();
        var seed = await TvBrowseFixture.SeedAsync(fixture, 1, 2, unknown: false);
        var sources = seed.Episodes.Select(source => source with
        {
            SeasonExternalId = "season-container",
            SeasonPoster = new("/library/metadata/season-container/thumb/1234567", "first")
        }).ToArray();
        await fixture.Store.WriteManyAsync(sources);
        var query = new SqliteTvScopeQueries(fixture.DatabasePath);
        var scope = CleanupScopes.Key(seed.Roots[0], 0);
        var before = (await query.OverviewAsync(seed.Roots[0], scope, new(), default)).Artwork.Candidates.Single();
        StringAssert.Contains(before.Url, "?v=");
        using var images = new ArtworkFixture();
        using var loader = new SqliteArtworkOnDemand(fixture.DatabasePath, images.Cache);
        await loader.LoadAsync(before.Key, default);
        Assert.AreEqual(1, images.Requests.Count);
        await loader.LoadAsync(before.Key, default);
        Assert.AreEqual(1, images.Requests.Count, "The same known reference must not issue another provider request.");
        await fixture.Store.WriteManyAsync(sources.Select(source => source with { SeasonPoster = source.SeasonPoster! with { Revision = "second" } }));
        var after = (await query.OverviewAsync(seed.Roots[0], scope, new(), default)).Artwork.Candidates.Single();
        Assert.AreEqual(before.Key, after.Key);
        Assert.AreEqual(before.AssetIdentity, after.AssetIdentity);
        Assert.AreNotEqual(before.Url, after.Url, "An uncached-in-metadata lazy reference must invalidate the browser/blob URL on revision change.");
        await loader.LoadAsync(after.Key, default);
        Assert.AreEqual(3, images.Requests.Count, "Changed known revision performs a conditional HEAD and fresh GET.");
        await loader.LoadAsync(after.Key, default);
        Assert.AreEqual(3, images.Requests.Count);
    }

    [TestMethod]
    public async Task EpisodeSearchContextsRetainExactArtworkAlongsideDirectSeriesHit()
    {
        await using var fixture = new TestFixture();
        var seed = await TvBrowseFixture.SeedAsync(fixture, 1, 65, unknown: false);
        var sources = await fixture.Store.ReadAllAsync<SourceItem>();
        await fixture.Store.WriteManyAsync(sources.Select(source => source with
        {
            Poster = new ArtworkReference(source.Kind == MediaKind.Series ? "/library/metadata/root/thumb/1234567" : "/library/metadata/episode-" + source.ExternalId + "/thumb/1234567"),
            SeasonExternalId = source.Kind == MediaKind.Episode ? "season-" + source.SeasonNumber : null,
            SeasonPoster = source.Kind == MediaKind.Episode ? new ArtworkReference(source.SeasonNumber == 2 ?
                "/library/metadata/root/thumb/7654321" : "/library/metadata/season-" + source.SeasonNumber + "/thumb/1234567") : null
        }));
        var query = new SqliteTvDiscoveryQueries(fixture.DatabasePath);
        var direct = (await query.ReadAsync("grouped", new() { Search = "Show 0000", ShowBlocked = true }, new CleanupPolicy(), default)).Items.Single();
        var episode = (await query.ReadAsync("grouped", new() { Search = "Episode 0031", ShowBlocked = true }, new CleanupPolicy(), default)).Items.Single();
        CollectionAssert.AreEqual(new[] { "series", "season" }, episode.Path.Select(context => context.Kind).ToArray());
        CollectionAssert.AreEqual(new[] { "Show 0000", "Season 1" }, episode.Path.Select(context => context.Title).ToArray());
        Assert.AreEqual(direct.Artwork.Candidates.Single().Url, episode.Path[0].Artwork.Candidates.Single().Url);
        Assert.IsTrue(episode.Path[1].Artwork.HasDistinctOwn);
        CollectionAssert.AreEqual(new[] { "season", "series" }, episode.Path[1].Artwork.Candidates.Select(candidate => candidate.Kind).ToArray());
        CollectionAssert.AreEqual(new[] { "episode", "season", "series" }, episode.Artwork.Candidates.Select(candidate => candidate.Kind).ToArray());
        var inherited = (await query.ReadAsync("grouped", new() { Search = "Episode 0061", ShowBlocked = true }, new CleanupPolicy(), default)).Items.Single();
        Assert.IsFalse(inherited.Path[1].Artwork.HasDistinctOwn);
        Assert.AreEqual(seed.Roots[0], inherited.Path[1].Artwork.Candidates.Single().OriginScopeKey);
    }

    [TestMethod]
    public async Task RetainedArtworkHasExactProvenanceAndBoundedOwnSeasonSeriesFallbacks()
    {
        await using var fixture = new TestFixture();
        var seed = await TvBrowseFixture.SeedAsync(fixture, 1, 65, unknown: false);
        var sources = await fixture.Store.ReadAllAsync<SourceItem>();
        await fixture.Store.WriteManyAsync(sources.Select(source => source with
        {
            Poster = new ArtworkReference(source.Kind == MediaKind.Series ? "/library/metadata/root/thumb/1234567" : "/library/metadata/episode-" + source.ExternalId + "/thumb/1234567"),
            SeasonExternalId = source.Kind == MediaKind.Episode ? "season-" + source.SeasonNumber : null,
            SeasonPoster = source.Kind == MediaKind.Episode ? new ArtworkReference(source.SeasonNumber == 2 ?
                "/library/metadata/root/thumb/7654321" : "/library/metadata/season-" + source.SeasonNumber + "/thumb/1234567") : null
        }));
        var query = new SqliteTvScopeQueries(fixture.DatabasePath);
        var season = await query.OverviewAsync(seed.Roots[0], CleanupScopes.Key(seed.Roots[0], 1), new(), default);
        Assert.IsTrue(season.Artwork.HasDistinctOwn, System.Text.Json.JsonSerializer.Serialize(season.Artwork));
        Assert.AreEqual(2, season.Artwork.Candidates.Length);
        Assert.AreEqual("season", season.Artwork.Candidates[0].Kind);
        Assert.IsFalse(season.Artwork.Candidates[0].IsInherited);
        Assert.AreEqual(seed.Roots[0], season.Artwork.Candidates[1].OriginScopeKey);
        var episode = await query.OverviewAsync(seed.Roots[0], CleanupScopes.Key(seed.Roots[0], 1, 3), new(), default);
        CollectionAssert.AreEqual(new[] { "episode", "season", "series" }, episode.Artwork.Candidates.Select(c => c.Kind).ToArray());
        Assert.IsTrue(episode.Artwork.Candidates.Skip(1).All(c => c.IsInherited));
        Assert.IsTrue(episode.Artwork.Candidates.All(c => c.Url.StartsWith("/api/v1/artwork/", StringComparison.Ordinal) && c.AssetIdentity.Length == 64));
        var duplicate = await query.OverviewAsync(seed.Roots[0], CleanupScopes.Key(seed.Roots[0], 2), new(), default);
        Assert.IsFalse(duplicate.Artwork.HasDistinctOwn, "Different revisions of the same root asset are inherited artwork.");
        Assert.AreEqual(1, duplicate.Artwork.Candidates.Length);
        Assert.AreEqual(seed.Roots[0], duplicate.Artwork.Candidates.Single().OriginScopeKey);
        Assert.IsTrue(duplicate.Artwork.Candidates.Single().IsInherited);
        var key = episode.Artwork.Candidates[0].Key;
        Assert.IsTrue(await fixture.Queries.CanReadArtworkAsync(key, null, false));
        Assert.IsFalse(await fixture.Queries.CanReadArtworkAsync(new string('0', 64), null, true));
        using var images = new ArtworkFixture();
        using var loader = new SqliteArtworkOnDemand(fixture.DatabasePath, images.Cache);
        await loader.LoadAsync(key, default);
        Assert.AreEqual(1, images.Requests.Count);
        Assert.IsNotNull(await images.Files.ReadAsync(key, default));
    }
}
