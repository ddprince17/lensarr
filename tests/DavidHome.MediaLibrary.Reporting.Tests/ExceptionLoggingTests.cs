using System.Text.Json;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Integrations;
using DavidHome.MediaLibrary.Reporting.Models;
using DavidHome.MediaLibrary.Reporting.Storage.Sqlite;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class ExceptionLoggingTests
{
    [TestMethod]
    public async Task OptionalArtworkFailureLogsItsCausesAndRetainsTheCachedImage()
    {
        await using var fixture = new TestFixture();
        using var images = new ArtworkFixture();
        var previous = (await images.Cache.UpdateAsync(images.Key, images.Connection, new("poster", "one"), default)).Image;
        var logger = new RecordingLogger<ArtworkHttpClient>();
        var client = new ArtworkHttpClient(images.Http, new PlainSecrets(), images.Files, logger, fixture.Diagnostics);
        images.Respond = _ => throw new HttpRequestException("Provider unavailable: private-key", new IOException("Transport interrupted."));

        var result = await client.UpdateAsync(images.Key, images.Connection, new("poster", "two"), default);

        Assert.AreEqual(previous, result.Image);
        Assert.IsFalse(result.Downloaded);
        Assert.IsNotNull(result.Warning);
        StringAssert.Contains(logger.Messages.Single(), images.Connection.Id);
        var diagnostic = logger.Exceptions.Single()!.ToString();
        StringAssert.Contains(diagnostic, "HttpRequestException");
        StringAssert.Contains(diagnostic, "Transport interrupted");
        StringAssert.Contains(diagnostic, "Stack trace:");
        Assert.IsFalse(diagnostic.Contains("private-key"));
    }

    [TestMethod]
    public async Task ArtworkStorageFailureIsLoggedByTheImportServiceBeforeUsingTheFallback()
    {
        await using var fixture = new TestFixture();
        var logger = new RecordingLogger<ArtworkSyncService>();
        var service = new ArtworkSyncService(new FailingArtworkCache(new IOException("Disk unavailable.", new UnauthorizedAccessException("Access denied."))),
            logger, fixture.Diagnostics);
        var previous = new CachedImage("poster", "version");
        var item = new SourceItem { Id = "movie", Kind = MediaKind.Movie, Poster = new("poster"), PosterImage = previous };

        var result = await service.ImportAsync(fixture.Connection("plex"), [item], [], default);

        Assert.AreEqual(1, result.Failed);
        Assert.AreEqual(previous, item.PosterImage);
        StringAssert.Contains(logger.Messages.Single(), "plex");
        StringAssert.Contains(logger.Exceptions.Single()!.ToString(), "Disk unavailable");
        StringAssert.Contains(logger.Exceptions.Single()!.ToString(), "Access denied");
    }

    [TestMethod]
    public async Task CorruptArtworkMetadataLogsTheParseFailureBeforeReturningACacheMiss()
    {
        using var images = new ArtworkFixture();
        await images.Cache.UpdateAsync(images.Key, images.Connection, new("poster"), default);
        await File.WriteAllTextAsync(Path.Combine(images.Path, images.Key + ".json"), "{broken");
        var logger = new RecordingLogger<FileArtworkStore>();
        var files = new FileArtworkStore(images.Path, logger);

        Assert.IsNull(await files.ReadAsync(images.Key, default));

        StringAssert.Contains(logger.Messages.Single(), images.Key);
        Assert.IsInstanceOfType<JsonException>(logger.Exceptions.Single());
    }
}
