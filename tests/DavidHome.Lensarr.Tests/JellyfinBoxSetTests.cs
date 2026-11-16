using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Integrations.Jellyfin;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.AspNetCore.WebUtilities;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class JellyfinBoxSetTests
{
    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task BoxSetsAreExcludedEvenWhenProviderIgnoresFilterWithoutChangingRawPaging(bool honorsFilter)
    {
        using var provider = Provider(honorsFilter);
        var snapshot = await provider.Connector.ReadAsync(provider.Connection with { ImportPlaybackReporting = false }, null, default);

        CollectionAssert.AreEquivalent(new[] { "movie0", "series0", "episode0" }, snapshot.Items.Select(item => item.ExternalId).ToArray());
        Assert.IsTrue(snapshot.CatalogComplete);
        var movie = snapshot.Items.Single(item => item.ExternalId == "movie0");
        Assert.AreEqual("The Collection", movie.Title);
        Assert.AreEqual("/media/movie0.mkv", movie.Files.Single().Path);
        var episode = snapshot.Items.Single(item => item.ExternalId == "episode0");
        Assert.AreEqual("series0", episode.SeriesExternalId);
        Assert.AreEqual(1, episode.SeasonNumber);
        Assert.AreEqual("/media/episode0.mkv", episode.Files.Single().Path);
        Assert.AreEqual("season-poster", episode.SeasonPoster!.Revision);
        var queries = provider.Requests.Where(uri => uri.AbsolutePath.EndsWith("/Items"))
            .Select(uri => QueryHelpers.ParseQuery(uri.Query)).ToArray();
        Assert.IsTrue(queries.All(query => query["excludeItemTypes"] == "BoxSet" && query["collapseBoxSetItems"] == "false"));
        var catalog = queries.Where(query => !query.ContainsKey("userId")).ToArray();
        Assert.IsTrue(catalog.All(query => query["includeItemTypes"] == "Movie,Series,Episode,Season"));
        CollectionAssert.AreEqual(honorsFilter ? new[] { 0, 2 } : [0, 2, 4], catalog
            .Select(query => int.Parse(query["startIndex"].ToString(), CultureInfo.InvariantCulture)).ToArray());
    }

    [TestMethod]
    public void DirectParsingCannotTurnEmptyBoxSetDirectoryIntoAMovieFile()
    {
        using var provider = Provider(false);
        using var row = JsonDocument.Parse(JsonSerializer.Serialize(Rows().Single(item => item.GetProperty("Type").GetString() == "BoxSet")));
        Assert.ThrowsException<ReportingException>(() => JellyfinConnector.ParseItem(provider.Connection, new("library", "All media", ""), row.RootElement));
    }

    [TestMethod]
    public async Task SuccessfulRepeatSyncRetiresOldContainerFromActiveQueriesAndRetainsCanonicalHistoryAndRealCopies()
    {
        await using var stored = new TestFixture();
        using var provider = Provider(false);
        await stored.InitializeAsync();
        var connection = provider.Connection with { ImportPlaybackReporting = false, DeletionEnabled = true };
        await stored.Store.WriteAsync(connection);
        await stored.Store.WriteAsync(stored.Connection("mirror"));
        var current = await provider.Connector.ReadAsync(connection, null, default);
        // This is the canonical shape emitted by the former fallback, which did not retain provider Type.
        var legacy = stored.Movie(connection.Id, "boxset0", "boxset") with
        {
            LibraryId = "library",
            Title = "1981 Collection",
            ProviderIds = [],
            Files = [new("/config/data/collections/1981 Collection [boxset]", null)]
        };
        var movie = current.Items.Single(item => item.ExternalId == "movie0");
        var mirror = movie with { Id = Identity.For("mirror", "movie0"), ConnectionId = "mirror" };
        await stored.SeedAsync([.. current.Items, legacy, mirror]);
        var before = await stored.Catalog.ReadAsync();
        var oldTitle = before.Titles.Single(title => title.Sources.Any(source => source.Id == legacy.Id));
        await stored.Store.WriteAsync(new PlayEvent
        {
            Id = "retained-history",
            ConnectionId = "mirror",
            ExternalItemId = "movie0",
            ExternalUserId = "viewer",
            StartedAt = stored.Now.AddDays(-1),
            Evidence = EvidenceKind.NativeHistory
        });
        var batch = new CleanupBatch
        {
            Id = "retained-plan",
            Targets = [new() { ItemKey = oldTitle.Key, Title = legacy.Title, SourceItemIds = [legacy.Id] }]
        };
        await stored.Store.WriteAsync(batch);
        Assert.AreEqual(1, (await stored.Queries.TitlesAsync(new() { Search = "1981" })).Items.Length);
        Assert.AreEqual(1, (await stored.Queries.FilesAsync(oldTitle.Key, connection.Id, new())).Items.Length);

        var sync = new SyncService(stored.Store, stored.Catalog, stored.Gate, [provider.Connector], new(false),
            stored.SyncStatus, stored.History, NullLogger<SyncService>.Instance, FakeExceptionDiagnostics.Instance);
        await sync.RefreshConnectionAsync(connection.Id, "admin", default);

        Assert.AreEqual(SyncRunStatus.Succeeded, (await stored.Store.ReadAllAsync<SyncRun>()).Single().Status);
        Assert.IsFalse((await stored.Store.ReadAsync<SourceItem>(legacy.Id))!.Available);
        Assert.IsNotNull(await stored.Store.ReadAsync<PlayEvent>("retained-history"));
        Assert.AreEqual(oldTitle.Key, (await stored.Store.ReadAsync<CleanupBatch>(batch.Id))!.Targets.Single().ItemKey);
        var after = await stored.Catalog.ReadAsync();
        Assert.IsFalse(after.Titles.Any(title => title.Key == oldTitle.Key));
        Assert.AreEqual(2, after.Titles.Single(title => title.Kind == MediaKind.Movie).Sources.Length);
        Assert.AreEqual(1, after.Sources.Count(source => source.Kind == MediaKind.Episode && source.Available));
        Assert.AreEqual(0, (await stored.Queries.TitlesAsync(new() { Search = "1981" })).Items.Length);
        Assert.AreEqual(0, (await stored.Queries.SearchTitlesAsync(new() { Search = "1981" })).Items.Length);
        Assert.AreEqual(0, (await stored.Queries.FilesAsync(oldTitle.Key, connection.Id, new())).Items.Length);
        var dashboard = await stored.Queries.DashboardAsync(null, null, true);
        Assert.AreEqual(1, dashboard.Movies);
        Assert.AreEqual(1, dashboard.Series);
        var cleanup = await stored.Queries.CleanupAsync(new() { IncludeNeverPlayed = true }, new() { ShowBlocked = true });
        Assert.IsFalse(cleanup.Items.Any(item => item.Metrics.Item.Key == oldTitle.Key));
        var discovery = new SqliteTvDiscoveryQueries(stored.DatabasePath);
        Assert.AreEqual(1L, (await discovery.ReadAsync("movies", new() { PageSize = 1 }, null, default)).TotalCount);
        Assert.AreEqual(0L, (await discovery.ReadAsync("movies", new() { Search = "1981" }, null, default)).TotalCount);
        Assert.AreEqual(1L, (await discovery.ReadAsync("movies", new() { MediaServerId = connection.Id }, null, default)).TotalCount);
        Assert.AreEqual(1L, (await discovery.ReadAsync("series", new(), null, default)).TotalCount);
        Assert.AreEqual(1L, (await discovery.ReadAsync("episodes", new(), null, default)).TotalCount);
        var person = new Person { Id = "recipient", LibraryAccessConfirmed = true, AllowedLibraryIds = ["*"] };
        await stored.Store.WriteAsync(person);
        var indexedReport = (await stored.Queries.ReportsAsync(batch.Id, new(), person.Id)).Items.Single();
        Assert.AreEqual(0, indexedReport.Requested.Length + indexedReport.Other.Length);
        var report = ReportService.Build(batch, person, after);
        Assert.AreEqual(0, report.Requested.Length + report.Other.Length);
        Assert.IsTrue(report.Warnings.Any(warning => warning.Contains("no longer available", StringComparison.Ordinal)));
        Assert.AreEqual("/media/movie0.mkv", (await stored.Store.ReadAsync<SourceItem>(mirror.Id))!.Files.Single().Path);
    }

    private static JellyfinImportFixture Provider(bool honorsFilter)
    {
        var fixture = new JellyfinImportFixture { Movies = 1, Series = 1, Episodes = 1, Users = 1 };
        var rows = Rows().Where(row => !honorsFilter || row.GetProperty("Type").GetString() != "BoxSet").ToArray();
        fixture.OverrideResponse = request =>
        {
            var query = QueryHelpers.ParseQuery(request.RequestUri!.Query);
            if (!request.RequestUri.AbsolutePath.EndsWith("/Items") || query.ContainsKey("userId"))
            {
                return null;
            }
            var offset = int.Parse(query["startIndex"].ToString(), CultureInfo.InvariantCulture);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { Items = rows.Skip(offset).Take(2), TotalRecordCount = rows.Length })
            };
        };
        return fixture;
    }

    private static JsonElement[] Rows() => JsonSerializer.Deserialize<JsonElement[]>("""
        [
          {"Id":"movie0","Type":"Movie","Name":"The Collection","ProviderIds":{"Tmdb":"42"},"Path":"/media/movie0.mkv","MediaSources":[{"Path":"/media/movie0.mkv","Size":1000}]},
          {"Id":"boxset0","Type":"BoxSet","Name":"1981 Collection","IsFolder":true,"Path":"/config/data/collections/1981 Collection [boxset]","MediaSources":[]},
          {"Id":"series0","Type":"Series","Name":"A show","ProviderIds":{"Tvdb":"84"}},
          {"Id":"season0","Type":"Season","Name":"Season 1","SeriesId":"series0","IndexNumber":1,"ImageTags":{"Primary":"season-poster"}},
          {"Id":"episode0","Type":"Episode","Name":"An episode","SeriesId":"series0","SeriesName":"A show","SeasonId":"season0","ParentIndexNumber":1,"IndexNumber":1,"MediaSources":[{"Path":"/media/episode0.mkv","Size":2000}]}
        ]
        """)!;
}
