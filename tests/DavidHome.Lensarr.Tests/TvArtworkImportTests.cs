using System.Text.Json;
using System.Net;
using System.Net.Http.Json;
using DavidHome.Lensarr.Integrations.Jellyfin;
using DavidHome.Lensarr.Integrations.Plex;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class TvArtworkImportTests
{
    [TestMethod]
    public async Task JellyfinSeasonMetadataSuppliesPostersWithoutImportingContainersAsTitlesOrDownloadingImages()
    {
        using var fixture = new JellyfinImportFixture { Movies = 0, Series = 1, Episodes = 1, Users = 0, CollectionType = "tvshows" };
        fixture.OverrideResponse = request => request.RequestUri!.AbsolutePath.EndsWith("/Items", StringComparison.Ordinal) &&
            !request.RequestUri.Query.Contains("userId=", StringComparison.Ordinal) ? new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    Items = new object[]
                    {
                        new { Id = "series0", Type = "Series", Name = "Show" },
                        new { Id = "season0", Type = "Season", Name = "Season 1", ImageTags = new { Primary = "season-tag" } },
                        new { Id = "episode0", Type = "Episode", Name = "Crossing", SeriesId = "series0", SeasonId = "season0", ParentIndexNumber = 1, IndexNumber = 3 }
                    },
                    TotalRecordCount = 3
                })
            } : null;
        var snapshot = await fixture.Connector.ReadAsync(fixture.Connection, null, default);
        Assert.AreEqual(2, snapshot.Items.Count);
        var episode = snapshot.Items.Single(item => item.Kind == MediaKind.Episode);
        Assert.AreEqual("season0", episode.SeasonExternalId);
        StringAssert.Contains(episode.SeasonPoster!.Url, "Items/season0/Images/Primary");
        Assert.AreEqual(0, snapshot.Counters.Count);
        Assert.IsFalse(fixture.Requests.Any(uri => uri.AbsolutePath.Contains("/Images/", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void PlexRetainsIndependentEpisodeAndSeasonArtworkWithoutInventingSourceIdentity()
    {
        using var json = JsonDocument.Parse("""
            {"ratingKey":"episode","type":"episode","title":"Crossing","grandparentRatingKey":"show",
             "parentRatingKey":"season-container","parentIndex":0,"index":3,
             "thumb":"/library/metadata/episode/thumb/1234567?X-Plex-Token=private",
             "parentThumb":"/library/metadata/season-container/thumb/7654321"}
            """);
        var item = PlexConnector.ParseItem(new() { Id = "plex" }, new("tv", "TV", "show"), json.RootElement);
        Assert.AreEqual("season-container", item.SeasonExternalId);
        Assert.AreEqual(0, item.SeasonNumber);
        Assert.AreEqual("/library/metadata/episode/thumb/1234567", item.Poster!.Url);
        Assert.AreEqual("/library/metadata/season-container/thumb/7654321", item.SeasonPoster!.Url);
        Assert.IsNull(item.PosterImage);
    }

    [TestMethod]
    public void JellyfinRetainsExplicitSeasonContainerAndEpisodeImageWithoutInventingSeasonImage()
    {
        using var json = JsonDocument.Parse("""
            {"Id":"episode","Type":"Episode","Name":"Crossing","SeriesId":"show","SeasonId":"season-container",
             "ParentIndexNumber":1,"IndexNumber":3,"ImageTags":{"Primary":"episode-tag"}}
            """);
        var item = JellyfinConnector.ParseItem(new() { Id = "jellyfin" }, new("tv", "TV", "tvshows"), json.RootElement);
        Assert.AreEqual("season-container", item.SeasonExternalId);
        StringAssert.Contains(item.Poster!.Url, "Items/episode/Images/Primary");
        Assert.IsNull(item.SeasonPoster, "The separate season metadata row supplies season art, never its episode image.");
    }
}
