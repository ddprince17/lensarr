using System.Security.Claims;
using System.Text.Json;
using DavidHome.Lensarr.Controllers;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;
using DavidHome.Lensarr.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class ArtworkSyncTests
{
    [TestMethod]
    public async Task CompleteSyncPersistsPostersAndAvatarsReusesThemAndReportsDownloadCounts()
    {
        await using var fixture = new TestFixture();
        using var images = new ArtworkFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        fixture.Plex.Snapshot = new ConnectorSnapshot
        {
            CatalogComplete = true,
            Items = [fixture.Movie("plex") with { Poster = new("poster", "one") }],
            Users = [new() { Id = Identity.For("plex", "42"), ConnectionId = "plex", ExternalId = "42", Name = "Invited person", Avatar = new("avatar") }]
        };
        var sync = new SyncService(fixture.Store, fixture.Catalog, fixture.Gate, [fixture.Plex], new(false),
            fixture.SyncStatus, fixture.History, NullLogger<SyncService>.Instance, FakeExceptionDiagnostics.Instance, new ArtworkSyncService(images.Cache, NullLogger<ArtworkSyncService>.Instance, FakeExceptionDiagnostics.Instance));
        // The image client intentionally uses this configured provider origin, including HTTP for a private server.
        await sync.RefreshAsync();
        await sync.RefreshAsync();

        var snapshot = await fixture.Catalog.ReadAsync();
        Assert.IsNotNull(snapshot.Titles.Single().Sources.Single().PosterImage);
        Assert.IsNotNull(snapshot.Users.Single().AvatarImage);
        Assert.AreEqual(2, images.Requests.Count);
        var runs = await fixture.Store.ReadAllAsync<SyncRun>();
        Assert.AreEqual(2, runs.Sum(run => run.Counts.ImagesDownloaded));
        Assert.AreEqual(2, runs.Sum(run => run.Counts.ImagesReused));
        Assert.AreEqual(0, runs.Sum(run => run.Counts.ImageFailures));

        var context = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, "admin")], "test")) };
        var library = new LibraryController(fixture.Queries) { ControllerContext = new() { HttpContext = context } };
        var result = (OkObjectResult)await library.LibraryAsync(new());
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(result.Value, ModelJson.Options));
        var poster = json.RootElement.GetProperty("items")[0].GetProperty("posterUrl").GetString()!;
        Assert.IsTrue(poster.StartsWith("/api/v1/artwork/"));
        Assert.IsTrue(poster.EndsWith(snapshot.Titles[0].Sources[0].PosterImage!.Hash));
        Assert.IsFalse(poster.Contains("local.test"));
        var accounts = fixture.CurrentPerson;
        var people = new PeopleController(fixture.Gate, fixture.Store, accounts, fixture.Cleanup, fixture.Queries, fixture.Duplicates, new PersonPreferenceService(fixture.Store, fixture.Gate), new LibraryAccessService(fixture.Store, new SqliteLibraryAccessQueries(fixture.DatabasePath), fixture.Clock, new(false), fixture.Gate))
        {
            ControllerContext = new() { HttpContext = context }
        };
        var personResult = (OkObjectResult)await people.BrowseAsync(new(), default);
        using var personJson = JsonDocument.Parse(JsonSerializer.Serialize(personResult.Value, ModelJson.Options));
        Assert.IsTrue(personJson.RootElement.GetProperty("items")[0].GetProperty("avatarUrl").GetString()!.Contains(snapshot.Users[0].AvatarImage!.Key));
    }

    [TestMethod]
    public async Task CachedImageAccessRespectsPersonLinkageAndNeverFetchesUpstreamOnPageViews()
    {
        await using var fixture = new TestFixture();
        using var images = new ArtworkFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        var image = (await images.Cache.UpdateAsync(images.Key, images.Connection, new("avatar"), default)).Image!;
        await fixture.Store.WriteManyAsync([new Person { Id = "own", Name = "Viewer" }, new Person { Id = "other", Name = "Other" }]);
        await fixture.Store.WriteAsync(new ExternalUser { Id = "user", ConnectionId = "plex", PersonId = "other", AvatarImage = image });
        await fixture.Authentication.CreateUserAsync("login", personId: "own");
        var context = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "login")], "test"))
        };
        var accounts = fixture.CurrentPerson;
        var controller = new ArtworkController(fixture.Queries, accounts, images.Files, new SqliteArtworkOnDemand(fixture.DatabasePath, images.Cache)) { ControllerContext = new() { HttpContext = context } };
        Assert.IsInstanceOfType<NotFoundResult>(await controller.ImageAsync(images.Key, default));
        await fixture.Store.WriteAsync(new Person { Id = "other", MergedIntoId = "own" });
        var own = (FileStreamResult)await controller.ImageAsync(images.Key, default);
        await using (own.FileStream)
        {
            Assert.AreEqual("image/png", own.ContentType);
            Assert.AreEqual('"' + image.Hash + '"', own.EntityTag!.ToString());
            Assert.AreEqual("private, max-age=86400", context.Response.Headers.CacheControl.ToString());
        }
        Assert.IsInstanceOfType<NotFoundResult>(await controller.ImageAsync(new string('b', 64), default));
        Assert.AreEqual(1, images.Requests.Count);
        // An orphaned file cannot be served even by an administrator after its source is removed.
        context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, "admin")], "test"));
        await fixture.Store.WriteAsync(new ExternalUser { Id = "user", ConnectionId = "plex", PersonId = "own" });
        Assert.IsInstanceOfType<NotFoundResult>(await controller.ImageAsync(images.Key, default));
    }

    [TestMethod]
    public async Task CachedOnlyArtworkServesHitsAndMissesWithoutProviderLoading()
    {
        await using var fixture = new TestFixture();
        using var images = new ArtworkFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        var image = (await images.Cache.UpdateAsync(images.Key, images.Connection, new("poster"), default)).Image!;
        var missing = new CachedImage(new string('c', 64), new string('d', 64));
        await fixture.SeedAsync(fixture.Movie("plex", "1") with { PosterImage = image }, fixture.Movie("plex", "2") with { PosterImage = missing });
        var context = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, "admin")], "test")) };
        var controller = new ArtworkController(fixture.Queries, fixture.CurrentPerson, images.Files, new SqliteArtworkOnDemand(fixture.DatabasePath, images.Cache))
        {
            ControllerContext = new() { HttpContext = context }
        };
        var before = images.Requests.Count;
        var hit = (FileStreamResult)await controller.CachedAsync(image.Key, default);
        await using (hit.FileStream)
        {
            using var buffer = new MemoryStream();
            await hit.FileStream.CopyToAsync(buffer);
            CollectionAssert.AreEqual(ArtworkFixture.Png, buffer.ToArray());
        }
        Assert.IsInstanceOfType<NotFoundResult>(await controller.CachedAsync(missing.Key, default));
        Assert.AreEqual(before, images.Requests.Count, "Cache-only hit and miss must not call the provider.");
    }

    [TestMethod]
    public async Task OptionalImageFailureKeepsLibrarySyncSuccessfulAndPreservesOldCachedArtwork()
    {
        await using var fixture = new TestFixture();
        using var images = new ArtworkFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        fixture.Plex.Snapshot = new ConnectorSnapshot { CatalogComplete = true, Items = [fixture.Movie("plex") with { Poster = new("poster", "one") }] };
        var sync = new SyncService(fixture.Store, fixture.Catalog, fixture.Gate, [fixture.Plex], new(false),
            fixture.SyncStatus, fixture.History, NullLogger<SyncService>.Instance, FakeExceptionDiagnostics.Instance, new ArtworkSyncService(images.Cache, NullLogger<ArtworkSyncService>.Instance, FakeExceptionDiagnostics.Instance));
        await sync.RefreshAsync();
        var before = (await fixture.Catalog.ReadAsync()).Titles.Single().Sources.Single().PosterImage;
        images.Respond = _ => throw new HttpRequestException("unavailable");
        fixture.Plex.Snapshot.Items[0].Poster = new("poster?version=two", "two");
        await sync.RefreshAsync();
        Assert.AreEqual(before, (await fixture.Catalog.ReadAsync()).Titles.Single().Sources.Single().PosterImage);
        Assert.IsNull((await fixture.Store.ReadAsync<Connection>("plex"))!.Error);
        var failedImageRun = (await fixture.Store.ReadAllAsync<SyncRun>()).Single(run => run.Counts.ImageFailures > 0);
        Assert.AreEqual(SyncRunStatus.Succeeded, failedImageRun.Status);
        Assert.IsTrue(failedImageRun.Warnings.Any(warning => warning.Contains("artwork")));
    }

    [TestMethod]
    public async Task ImageProgrammingErrorsAndCallerCancellationPropagate()
    {
        using var images = new ArtworkFixture();
        var service = new ArtworkSyncService(images.Cache, NullLogger<ArtworkSyncService>.Instance, FakeExceptionDiagnostics.Instance);
        var item = new SourceItem { Id = "movie", Poster = new("poster"), Kind = MediaKind.Movie };
        images.Respond = _ => throw new InvalidOperationException("defect");
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => service.ImportAsync(images.Connection, [item], [], default));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsExceptionAsync<TaskCanceledException>(() => service.ImportAsync(images.Connection, [item], [], cancellation.Token));
    }
}
