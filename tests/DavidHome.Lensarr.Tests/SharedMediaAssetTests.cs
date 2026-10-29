using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class SharedMediaAssetTests
{
    [TestMethod]
    public async Task FilenameLinksIgnoreDifferentFolderLayoutsAndDeduplicateIndexedStorageAndDeletion()
    {
        await using var fixture = new TestFixture();
        await SeedAsync(fixture);
        var title = (await fixture.Catalog.ReadAsync()).Titles.Single();
        Assert.AreEqual(1000L, title.EstimatedBytes);
        Assert.AreEqual(1, title.AssetKeys.Length);
        Assert.IsTrue(title.SharedAssetsVerified);
        var indexed = await fixture.Queries.TitlesAsync(new());
        Assert.AreEqual(1000L, indexed.Items.Single().Item.EstimatedBytes);
        var batch = await fixture.Cleanup.CreateAsync("Shared files", new() { IncludeNeverPlayed = true }, [title.Key], "admin", default);
        await fixture.Workflow.StartNoticesAsync(batch.Id, "admin", default);
        await fixture.Workflow.ConfirmNoticesAsync(batch.Id, "admin", default);

        await fixture.ExecuteReviewedAsync(batch.Id, "admin", default);

        Assert.AreEqual(1, fixture.Plex.Deletes + fixture.Jellyfin.Deletes);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task RemovingLinksOrMovingFilesInvalidatesFinalReviewedDeletion(bool moveFile)
    {
        await using var fixture = new TestFixture();
        await SeedAsync(fixture);
        var title = (await fixture.Catalog.ReadAsync()).Titles.Single();
        var batch = await fixture.Cleanup.CreateAsync("Reviewed", new() { IncludeNeverPlayed = true }, [title.Key], "admin", default);
        await fixture.Workflow.StartNoticesAsync(batch.Id, "admin", default);
        await fixture.Workflow.ConfirmNoticesAsync(batch.Id, "admin", default);
        await fixture.PrepareExecutionAsync(batch.Id);
        if (moveFile)
        {
            fixture.Plex.Verified = [fixture.Plex.Verified[0] with { Files = [new("/replacement/folder/arrival.mkv", 1000)] }];
        }
        else
        {
            var connections = await fixture.Store.ReadAllAsync<Connection>();
            await fixture.Store.WriteManyAsync(SharedMediaGroups.Update(connections.Single(connection => connection.Id == "plex"), [], connections));
            Assert.AreEqual(2000L, (await fixture.Queries.TitlesAsync(new())).Items.Single().Item.EstimatedBytes);
        }

        await fixture.Cleanup.ExecuteAsync(batch.Id, "admin", default);

        Assert.AreEqual(0, fixture.Plex.Deletes + fixture.Jellyfin.Deletes);
        Assert.AreEqual(TargetStatus.Skipped, (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.Targets.Single().Status);
    }

    [TestMethod]
    public async Task ConflictingSizesAndAmbiguousBasenamesRemainIneligible()
    {
        await using var fixture = new TestFixture();
        await SeedAsync(fixture);
        var mirror = fixture.Jellyfin.Verified[0];
        await fixture.Store.WriteAsync(mirror with { Files = [new(mirror.Files[0].Path, 900)] });
        Assert.IsFalse((await fixture.Catalog.ReadAsync()).Titles.Single().SharedAssetsVerified);
        Assert.IsFalse((await fixture.Queries.CleanupAsync(new() { IncludeNeverPlayed = true }, new() { ShowBlocked = true })).Items.Single().Eligible);
        await fixture.Store.WriteAsync(mirror);
        var original = fixture.Plex.Verified[0];
        await fixture.Store.WriteAsync(original with { Files = [.. original.Files, new("/another/arrival.mkv", 1000)] });
        var ambiguous = (await fixture.Catalog.ReadAsync()).Titles.Single();
        Assert.IsTrue(ambiguous.AmbiguousFileNames);
        Assert.AreEqual(3000L, ambiguous.EstimatedBytes);
        var candidate = (await fixture.Queries.CleanupAsync(new() { IncludeNeverPlayed = true }, new() { ShowBlocked = true })).Items.Single();
        Assert.IsFalse(candidate.Eligible);
        Assert.IsTrue(candidate.Reasons.Any(reason => reason.Contains("Several files")));
    }

    [TestMethod]
    public async Task SameBasenamesAcrossDifferentTitlesDoNotMergeAndExactCrossTitleReferencesStillBlockDeletion()
    {
        await using var fixture = new TestFixture();
        await SeedAsync(fixture);
        await fixture.SeedAsync(fixture.Movie("plex", "2", "different-title") with { Title = "Other movie", Files = [new("/another/movie/arrival.mkv", 1000)] });
        var titles = (await fixture.Catalog.ReadAsync()).Titles;
        Assert.AreEqual(2, titles.Length);
        Assert.AreEqual(2, titles.SelectMany(title => title.AssetKeys).Distinct().Count());
        await fixture.Store.WriteAsync(fixture.Movie("plex", "2", "different-title") with { Title = "Other movie", Files = fixture.Plex.Verified[0].Files });
        var candidates = await fixture.Queries.CleanupAsync(new() { IncludeNeverPlayed = true }, new() { ShowBlocked = true });
        Assert.AreEqual(2, candidates.Items.Length);
        Assert.IsTrue(candidates.Items.All(candidate => candidate.Reasons.Any(reason => reason.Contains("referenced by another title"))));
    }

    [TestMethod]
    public async Task MatchingEpisodesUseTheirNumbersAndKeepGenericEpisodeFilenamesSeparate()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteManyAsync([fixture.Connection("plex") with { StorageRoots = [], SharedMediaGroupId = "shared" },
            fixture.Connection("jf", ProviderKind.Jellyfin) with { StorageRoots = [], SharedMediaGroupId = "shared" }]);
        var sources = new List<SourceItem>();
        foreach (var id in new[] { "plex", "jf" })
        {
            sources.Add(fixture.Movie(id) with { Kind = MediaKind.Series, Files = [] });
            foreach (var episode in new[] { 1, 2 })
            {
                sources.Add(fixture.Movie(id, "ep-" + episode) with
                {
                    Kind = MediaKind.Episode,
                    SeriesExternalId = "1",
                    ProviderIds = [],
                    SeasonNumber = 1,
                    EpisodeNumber = episode,
                    Files = [new("/" + id + "/episode-" + episode + "/episode.mkv", 1000)]
                });
            }
        }
        await fixture.SeedAsync([.. sources]);
        var title = (await fixture.Catalog.ReadAsync()).Titles.Single();
        Assert.IsTrue(title.SharedAssetsVerified);
        Assert.AreEqual(2, title.AssetKeys.Length);
        Assert.AreEqual(2000L, title.EstimatedBytes);
        foreach (var second in sources.Where(source => source.Kind == MediaKind.Episode && source.EpisodeNumber == 2))
        {
            var first = sources.Single(source => source.ConnectionId == second.ConnectionId && source.Kind == MediaKind.Episode && source.EpisodeNumber == 1);
            await fixture.Store.WriteAsync(second with { Files = first.Files });
        }
        var multiEpisode = (await fixture.Catalog.ReadAsync()).Titles.Single();
        Assert.IsTrue(multiEpisode.SharedAssetsVerified);
        Assert.AreEqual(1, multiEpisode.AssetKeys.Length, "One physical file referenced by two episode identities still counts once.");
        Assert.AreEqual(1000L, (await fixture.Queries.TitlesAsync(new())).Items.Single().Item.EstimatedBytes);
        var missingNumber = sources.First(source => source.Kind == MediaKind.Episode);
        await fixture.Store.WriteAsync(missingNumber with { EpisodeNumber = null });
        Assert.IsFalse((await fixture.Catalog.ReadAsync()).Titles.Single().SharedAssetsVerified);
        Assert.IsFalse((await fixture.Queries.TitlesAsync(new())).Items.Single().Item.SharedAssetsVerified, "Episode numbering changes must refresh derived file identities.");
    }

    [TestMethod]
    public async Task PartialFileSetOverlapsAndDifferentExtensionsKeepTheirExistingMeaning()
    {
        await using var fixture = new TestFixture();
        await SeedAsync(fixture);
        var original = fixture.Plex.Verified[0];
        await fixture.Store.WriteAsync(original with { Files = [.. original.Files, new("/plex/extra.mkv", 1000)] });
        var overlap = (await fixture.Queries.CleanupAsync(new() { IncludeNeverPlayed = true }, new() { ShowBlocked = true })).Items.Single();
        Assert.IsTrue(overlap.Reasons.Any(reason => reason.Contains("partially overlap")));
        await fixture.Store.WriteAsync(original with { Files = [new("/plex/arrival.mp4", 1000)] });
        var separate = (await fixture.Catalog.ReadAsync()).Titles.Single();
        Assert.AreEqual(2, separate.AssetKeys.Length);
        Assert.AreEqual(2000L, separate.EstimatedBytes);
    }

    private static async Task SeedAsync(TestFixture fixture)
    {
        await fixture.InitializeAsync();
        await fixture.Store.WriteManyAsync([fixture.Connection("plex") with { StorageRoots = [], SharedMediaGroupId = "shared" },
            fixture.Connection("jf", ProviderKind.Jellyfin) with { StorageRoots = [], SharedMediaGroupId = "shared" }]);
        var original = fixture.Movie("plex") with { Files = [new("/plex/movies/arrival.mkv", 1000)] };
        var mirror = fixture.Movie("jf") with { Files = [new("/jellyfin/completely/different/folders/ARRIVAL.MKV", 1000)] };
        await fixture.SeedAsync(original, mirror);
        fixture.Plex.Snapshot = new() { CatalogComplete = true, Items = [original] };
        fixture.Jellyfin.Snapshot = new() { CatalogComplete = true, Items = [mirror] };
        fixture.Plex.Verified = [original];
        fixture.Jellyfin.Verified = [mirror];
    }
}
