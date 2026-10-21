using System.Net;
using System.Text;
using DavidHome.MediaLibrary.Reporting.Integrations;
using DavidHome.MediaLibrary.Reporting.Models;
using DavidHome.MediaLibrary.Reporting.Storage.Sqlite;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class ArtworkCacheTests
{
    [DataTestMethod]
    [DataRow(null)]
    [DataRow("image-version")]
    public async Task CachedImagesWithNoValidatorsOrStableApiRevisionNeedNoMoreRequests(string? revision)
    {
        using var fixture = new ArtworkFixture();
        fixture.Respond = _ => ArtworkFixture.Image(revision is null ? null : "tag");
        var reference = new ArtworkReference("/library/metadata/7/thumb/1720000000", revision);
        var first = await fixture.Cache.UpdateAsync(fixture.Key, fixture.Connection, reference, default);
        var restarted = new ArtworkHttpClient(fixture.Http, new PlainSecrets(), new FileArtworkStore(fixture.Path, NullLogger<FileArtworkStore>.Instance), NullLogger<ArtworkHttpClient>.Instance, FakeExceptionDiagnostics.Instance);
        var second = await restarted.UpdateAsync(fixture.Key, fixture.Connection, reference, default);

        Assert.IsTrue(first.Downloaded);
        Assert.IsFalse(second.Downloaded);
        Assert.AreEqual(first.Image, second.Image);
        Assert.AreEqual(1, fixture.Requests.Count);
        Assert.IsTrue(fixture.Requests.Single().Contains("/base/library/metadata/7/thumb/1720000000"));
        var file = (await fixture.Files.OpenAsync(fixture.Key, default))!.Value;
        await using var content = file.Content;
        Assert.AreEqual("image/png", file.Entry.ContentType);
        Assert.AreEqual(ArtworkFixture.Png.Length, content.Length);
    }

    [DataTestMethod]
    [DataRow(ProviderKind.Plex)]
    [DataRow(ProviderKind.Jellyfin)]
    public async Task EntityTagsRevalidateWithHeadAndOnlyDownloadChangedContent(ProviderKind kind)
    {
        using var fixture = new ArtworkFixture();
        var connection = fixture.Connection with
        {
            Kind = kind
        };
        fixture.Respond = _ => ArtworkFixture.Image("one");
        var reference = new ArtworkReference("poster");
        var first = await fixture.Cache.UpdateAsync(fixture.Key, connection, reference, default);
        fixture.Respond = request =>
        {
            Assert.AreEqual(HttpMethod.Head, request.Method);
            if (kind == ProviderKind.Jellyfin)
            {
                Assert.AreEqual("MediaBrowser Token=\"private-key\"", request.Headers.Authorization?.ToString());
                Assert.IsFalse(request.Headers.Contains("X-Emby-Token"));
            }
            Assert.AreEqual("\"one\"", request.Headers.IfNoneMatch.Single().ToString());
            return ArtworkFixture.Image("one");
        };
        var same = await fixture.Cache.UpdateAsync(fixture.Key, connection, reference, default);
        Assert.AreEqual(first.Image, same.Image);
        Assert.IsFalse(same.Downloaded);
        fixture.Respond = request =>
        {
            if (kind == ProviderKind.Jellyfin)
            {
                Assert.AreEqual("MediaBrowser Token=\"private-key\"", request.Headers.Authorization?.ToString());
            }
            Assert.AreEqual("\"one\"", request.Headers.IfNoneMatch.Single().ToString());
            return ArtworkFixture.Image("two", bytes: [.. ArtworkFixture.Png, 0]);
        };
        var changed = await fixture.Cache.UpdateAsync(fixture.Key, connection, reference, default);
        Assert.IsTrue(changed.Downloaded);
        Assert.AreNotEqual(first.Image!.Hash, changed.Image!.Hash);
        Assert.AreEqual(4, fixture.Requests.Count);
        Assert.AreEqual(2, fixture.Requests.Count(request => request.StartsWith("GET")));
    }

    [TestMethod]
    public async Task LastModifiedAndNotModifiedAvoidRepeatedImageDownloads()
    {
        using var fixture = new ArtworkFixture();
        var modified = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        fixture.Respond = _ => ArtworkFixture.Image(modified: modified);
        var reference = new ArtworkReference("poster");
        var first = await fixture.Cache.UpdateAsync(fixture.Key, fixture.Connection, reference, default);
        fixture.Respond = request =>
        {
            Assert.AreEqual(modified, request.Headers.IfModifiedSince);
            return new HttpResponseMessage(HttpStatusCode.NotModified);
        };
        Assert.AreEqual(first.Image, (await fixture.Cache.UpdateAsync(fixture.Key, fixture.Connection, reference, default)).Image);
        fixture.Respond = _ => ArtworkFixture.Image(modified: modified.AddDays(1), bytes: [.. ArtworkFixture.Png, 1]);
        Assert.IsTrue((await fixture.Cache.UpdateAsync(fixture.Key, fixture.Connection, reference, default)).Downloaded);
        Assert.AreEqual(4, fixture.Requests.Count);
    }

    [DataTestMethod]
    [DataRow(304)]
    [DataRow(200)]
    public async Task ServersWithoutHeadSupportUseConditionalGetWithoutReadingUnchangedBodies(int status)
    {
        using var fixture = new ArtworkFixture();
        fixture.Respond = _ => ArtworkFixture.Image("old");
        var reference = new ArtworkReference("poster");
        var first = await fixture.Cache.UpdateAsync(fixture.Key, fixture.Connection, reference, default);
        fixture.Respond = request => request.Method == HttpMethod.Head
            ? new HttpResponseMessage(HttpStatusCode.MethodNotAllowed)
            : status == 304 ? new HttpResponseMessage(HttpStatusCode.NotModified) : new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("not even an image; this body must not be read")
            };
        var result = await fixture.Cache.UpdateAsync(fixture.Key, fixture.Connection, reference, default);
        Assert.IsFalse(result.Downloaded);
        Assert.AreEqual(first.Image, result.Image);
        Assert.IsNull(result.Warning);
        Assert.AreEqual(3, fixture.Requests.Count);
    }

    [TestMethod]
    public async Task ChangedApiTagsOrLocationsDownloadOnceAndPersistNewRevision()
    {
        using var fixture = new ArtworkFixture();
        await fixture.Cache.UpdateAsync(fixture.Key, fixture.Connection, new("poster?tag=one", "one"), default);
        var changed = new ArtworkReference("poster?tag=two", "two");
        Assert.IsTrue((await fixture.Cache.UpdateAsync(fixture.Key, fixture.Connection, changed, default)).Downloaded);
        Assert.IsFalse((await fixture.Cache.UpdateAsync(fixture.Key, fixture.Connection, changed, default)).Downloaded);
        Assert.AreEqual(2, fixture.Requests.Count);
        Assert.AreEqual("two", (await fixture.Files.ReadAsync(fixture.Key, default))!.Revision);
    }

    [TestMethod]
    public async Task ExpectedRefreshFailurePreservesTheCachedImageAndNeverExposesCredentials()
    {
        using var fixture = new ArtworkFixture();
        fixture.Respond = _ => ArtworkFixture.Image("old");
        var first = await fixture.Cache.UpdateAsync(fixture.Key, fixture.Connection, new("poster"), default);
        fixture.Respond = _ => new HttpResponseMessage(HttpStatusCode.Unauthorized);
        var result = await fixture.Cache.UpdateAsync(fixture.Key, fixture.Connection, new("poster"), default);
        Assert.AreEqual(first.Image, result.Image);
        Assert.IsNotNull(result.Warning);
        Assert.IsFalse(result.Warning.Contains("private-key"));
        var missing = await fixture.Cache.UpdateAsync(new string('a', 64), fixture.Connection, new("missing"), default);
        Assert.IsNull(missing.Image);
        Assert.IsNotNull(missing.Warning);
    }

    [DataTestMethod]
    [DataRow(ProviderKind.Plex)]
    [DataRow(ProviderKind.Jellyfin)]
    public async Task ImageCredentialsStayOnTheirOriginAndAreNeverPersistedInUrls(ProviderKind kind)
    {
        using var fixture = new ArtworkFixture();
        fixture.Respond = request =>
        {
            Assert.IsFalse(request.RequestUri!.Query.Contains("token", StringComparison.OrdinalIgnoreCase));
            if (request.RequestUri.Host == "provider.example.test")
            {
                if (kind == ProviderKind.Jellyfin)
                {
                    Assert.AreEqual("MediaBrowser Token=\"private-key\"", request.Headers.Authorization?.ToString());
                    Assert.IsFalse(request.Headers.Contains("X-Emby-Token"));
                    Assert.IsFalse(request.Headers.Contains("X-Plex-Token"));
                }
                else
                {
                    Assert.AreEqual("private-key", request.Headers.GetValues("X-Plex-Token").Single());
                    Assert.IsNull(request.Headers.Authorization);
                }
                return new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("https://images.example.test/user.png") } };
            }
            Assert.IsNull(request.Headers.Authorization);
            Assert.IsFalse(request.Headers.Contains("X-Plex-Token"));
            Assert.IsFalse(request.Headers.Contains("X-Emby-Token"));
            Assert.IsFalse(request.Headers.Contains("X-Api-Key"));
            return ArtworkFixture.Image();
        };
        var result = await fixture.Cache.UpdateAsync(fixture.Key, fixture.Connection with
        {
            Kind = kind
        },
            ArtworkReference.From("poster?X-Plex-Token=must-not-store&size=200")!, default);
        Assert.IsTrue(result.Downloaded);
        var stored = await File.ReadAllTextAsync(System.IO.Path.Combine(fixture.Path, fixture.Key + ".json"));
        Assert.IsFalse(stored.Contains("must-not-store"));
        Assert.IsFalse(stored.Contains("private-key"));
        Assert.AreEqual(2, fixture.Requests.Count);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task InvalidOrOversizedImageContentUsesFallback(bool oversized)
    {
        using var fixture = new ArtworkFixture();
        fixture.Respond = _ => ArtworkFixture.Image(bytes: oversized ? new byte[8 * 1024 * 1024 + 1] : Encoding.UTF8.GetBytes("<svg onload='bad()'></svg>"));
        var result = await fixture.Cache.UpdateAsync(fixture.Key, fixture.Connection, new("poster"), default);
        Assert.IsNull(result.Image);
        Assert.IsFalse(result.Downloaded);
        Assert.IsNotNull(result.Warning);
        Assert.IsNull(await fixture.Files.ReadAsync(fixture.Key, default));
    }

    [TestMethod]
    public async Task CorruptedDerivedMetadataIsRepairedAndKeysCannotEscapeTheCacheDirectory()
    {
        using var fixture = new ArtworkFixture();
        var reference = new ArtworkReference("poster");
        await fixture.Cache.UpdateAsync(fixture.Key, fixture.Connection, reference, default);
        await File.WriteAllTextAsync(System.IO.Path.Combine(fixture.Path, fixture.Key + ".json"), "not-json");
        Assert.IsTrue((await fixture.Cache.UpdateAsync(fixture.Key, fixture.Connection, reference, default)).Downloaded);
        Assert.IsNull(await fixture.Files.OpenAsync("../outside", default));
        Assert.AreEqual(2, fixture.Requests.Count);
    }
}
