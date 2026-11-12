using System.Net;
using System.Net.Http.Json;
using DavidHome.Lensarr.Models;
using Microsoft.AspNetCore.WebUtilities;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class JellyfinCollectionTypeTests
{
    [DataTestMethod]
    [DataRow("movies", "Movie", "Movie", 3, 3)]
    [DataRow("tvshows", "Series,Episode,Season", "Episode", 3, 2)]
    [DataRow("TVShows", "Series,Episode,Season", "Episode", 3, 2)]
    [DataRow("mixed", "Movie,Series,Episode,Season", "Movie,Episode", 6, 5)]
    [DataRow("", "Movie,Series,Episode,Season", "Movie,Episode", 6, 5)]
    [DataRow(null, "Movie,Series,Episode,Season", "Movie,Episode", 6, 5)]
    public async Task LibraryCollectionTypeDrivesCatalogCountersAndPlaybackFilters(string? collectionType,
        string catalogKinds, string playableKinds, int items, int counters)
    {
        using var fixture = new JellyfinImportFixture { Movies = 3, Series = 1, Episodes = 2, Users = 1, CollectionType = collectionType };

        var snapshot = await fixture.Connector.ReadAsync(fixture.Connection, null, default);

        Assert.AreEqual(items, snapshot.Items.Count);
        Assert.AreEqual(counters, snapshot.Counters.Count);
        Assert.AreEqual(2, snapshot.Events.Count, "Movie-only and TV-only libraries must both retain their playback history.");
        Assert.AreEqual(1, snapshot.Probe!.Libraries.Length);
        Assert.AreEqual(collectionType ?? "", snapshot.Probe.Libraries[0].Type);
        Assert.IsTrue(snapshot.CatalogComplete);
        var itemRequests = fixture.Requests.Where(uri => uri.AbsolutePath.EndsWith("/Items")).Select(uri => QueryHelpers.ParseQuery(uri.Query)).ToArray();
        Assert.IsTrue(itemRequests.Where(query => !query.ContainsKey("userId")).All(query => query["includeItemTypes"] == catalogKinds));
        Assert.IsTrue(itemRequests.Where(query => query.ContainsKey("userId")).All(query => query["includeItemTypes"] == playableKinds));
        var historyRequests = fixture.Requests.Where(uri => uri.AbsolutePath.Contains("user_usage_stats/")).ToArray();
        Assert.AreEqual(3, historyRequests.Length);
        Assert.IsTrue(historyRequests.All(uri => QueryHelpers.ParseQuery(uri.Query)["filter"] == playableKinds),
            "Collection type names are not valid playback item filters.");
        Assert.IsTrue(snapshot.Events.All(play => snapshot.Items.Any(item => item.ExternalId == play.ExternalItemId)));
    }

    [DataTestMethod]
    [DataRow("music")]
    [DataRow("musicvideos")]
    [DataRow("homevideos")]
    [DataRow("boxsets")]
    [DataRow("books")]
    [DataRow("photos")]
    [DataRow("a-future-library-type")]
    public async Task UnrelatedCollectionsNeverCauseAnUnfilteredItemOrHistoryRequest(string collectionType)
    {
        using var fixture = new JellyfinImportFixture { Users = 1, CollectionType = collectionType };

        var snapshot = await fixture.Connector.ReadAsync(fixture.Connection with
        {
            LibraryIds = ["library"]
        }, null, default);

        Assert.AreEqual(0, snapshot.Probe!.Libraries.Length);
        Assert.AreEqual(0, snapshot.Items.Count);
        Assert.AreEqual(0, snapshot.Counters.Count);
        Assert.AreEqual(0, snapshot.Events.Count);
        Assert.IsNull(snapshot.PlaybackHistoryVersion);
        Assert.IsFalse(fixture.Requests.Any(uri => uri.AbsolutePath.EndsWith("/Items") || uri.AbsolutePath.Contains("user_usage_stats/")));
    }

    [TestMethod]
    public async Task SelectedLibrariesDeterminePlaybackKindsBeforeQueryingThePlugin()
    {
        using var fixture = new JellyfinImportFixture { CollectionType = "tvshows", IncludeOtherLibrary = true, Users = 1 };

        var snapshot = await fixture.Connector.ReadAsync(fixture.Connection with
        {
            LibraryIds = ["library"]
        }, null, default);

        Assert.IsTrue(snapshot.Items.All(item => item.Kind is MediaKind.Series or MediaKind.Episode));
        Assert.IsTrue(snapshot.Counters.All(counter => counter.ExternalItemId.StartsWith("episode")));
        Assert.IsTrue(snapshot.Events.All(play => play.ExternalItemId == "episode0"));
        Assert.IsTrue(fixture.Requests.Where(uri => uri.AbsolutePath.Contains("user_usage_stats/")).All(uri =>
            QueryHelpers.ParseQuery(uri.Query)["filter"] == "Episode"));
        Assert.IsTrue(fixture.Requests.Where(uri => uri.AbsolutePath.EndsWith("/Items")).All(uri =>
            QueryHelpers.ParseQuery(uri.Query)["parentId"] == "library"));
    }

    [TestMethod]
    public async Task MixedSelectedLibrariesUnionPlaybackKindsOnceInAStableOrder()
    {
        using var fixture = new JellyfinImportFixture { CollectionType = "tvshows", IncludeOtherLibrary = true, Users = 1 };

        var snapshot = await fixture.Connector.ReadAsync(fixture.Connection, null, default);

        Assert.AreEqual(2, snapshot.Probe!.Libraries.Length);
        Assert.IsTrue(fixture.Requests.Where(uri => uri.AbsolutePath.Contains("user_usage_stats/")).All(uri =>
            QueryHelpers.ParseQuery(uri.Query)["filter"] == "Movie,Episode"));
    }

    [TestMethod]
    public async Task ExplicitMixedCollectionsRemainAvailableBesideMusicAndUnknownCollections()
    {
        using var fixture = new JellyfinImportFixture { CollectionType = "mixed", Users = 1 };
        fixture.OverrideResponse = request => request.RequestUri!.AbsolutePath.EndsWith("/Library/VirtualFolders")
            ? new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new[]
                {
                    new { ItemId = "library", Name = "Mixed movies and TV", CollectionType = "mixed" },
                    new { ItemId = "music", Name = "Music", CollectionType = "music" },
                    new { ItemId = "future", Name = "Unknown", CollectionType = "future-type" }
                })
            } : null;

        var snapshot = await fixture.Connector.ReadAsync(fixture.Connection, null, default);

        Assert.AreEqual("library", snapshot.Probe!.Libraries.Single().Id);
        Assert.IsTrue(snapshot.Items.Any(item => item.Kind == MediaKind.Movie));
        Assert.IsTrue(snapshot.Items.Any(item => item.Kind == MediaKind.Series));
        Assert.IsTrue(snapshot.Items.Any(item => item.Kind == MediaKind.Episode));
        Assert.IsTrue(fixture.Requests.Where(uri => uri.AbsolutePath.EndsWith("/Items")).All(uri =>
            QueryHelpers.ParseQuery(uri.Query)["parentId"] == "library"));
    }
}
