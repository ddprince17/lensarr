using System.Text.Json;
using DavidHome.MediaLibrary.Reporting.Integrations;
using DavidHome.MediaLibrary.Reporting.Integrations.Jellyfin;
using DavidHome.MediaLibrary.Reporting.Integrations.Plex;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class ArtworkProviderTests
{
    [TestMethod]
    public void PlexPostersUseImageSpecificRevisionAndJellyfinUsesPrimaryImageTags()
    {
        using var plex = JsonDocument.Parse("""{"ratingKey":"7","type":"movie","title":"Film","thumb":"/library/metadata/7/thumb/1720000000"}""");
        var p = PlexConnector.ParseItem(new()
        {
            Id = "p"
        }, new("movies", "Movies", "movie"), plex.RootElement);
        Assert.AreEqual("1720000000", p.Poster!.Revision);
        using var jellyfin = JsonDocument.Parse("""{"Id":"7","Type":"Movie","Name":"Film","ImageTags":{"Primary":"image-tag"}}""");
        var j = JellyfinConnector.ParseItem(new()
        {
            Id = "j"
        }, new("movies", "Movies", "movies"), jellyfin.RootElement);
        Assert.AreEqual("image-tag", j.Poster!.Revision);
        Assert.IsTrue(j.Poster.Url.StartsWith("Items/7/Images/Primary?tag=image-tag"));
        using var missing = JsonDocument.Parse("""{"Id":"8","Type":"Movie","Name":"No image"}""");
        Assert.IsNull(JellyfinConnector.ParseItem(new()
        {
            Id = "j"
        }, new("movies", "Movies", "movies"), missing.RootElement).Poster);
    }

    [TestMethod]
    public async Task PlexImportsOwnerInvitedAndManagedAvatarsFromTheDirectory()
    {
        using var handler = new ResponseHandler(request =>
        {
            var payload = PlexImportPayloads.Read(request);
            return request.RequestUri!.AbsolutePath switch
            {
                "/api/v2/user" => payload.Replace("\"username\":\"owner\"", "\"username\":\"owner\",\"thumb\":\"https://images.example.test/owner.png\""),
                "/api/users" => payload.Replace("id=\"42\"", "id=\"42\" thumb=\"https://images.example.test/friend.png\""),
                "/api/home/users" => payload.Replace("id=\"43\"", "id=\"43\" thumb=\"https://images.example.test/kids.png\""),
                _ => payload
            };
        });
        using var http = new HttpClient(handler);
        var connector = new PlexConnector(new PlatformHttp(http, new PlainSecrets()), new PlexUserDirectoryClient(http, new PlainSecrets()), NullLogger<PlexConnector>.Instance, FakeExceptionDiagnostics.Instance);
        var snapshot = await connector.ReadAsync(new()
        {
            Id = "p",
            BaseUrl = "https://server.example.test",
            SecretCiphertext = "key",
            Kind = ProviderKind.Plex
        }, null, default);
        Assert.AreEqual("https://images.example.test/owner.png", snapshot.Users.Single(user => user.ExternalId == "1").Avatar!.Url);
        Assert.AreEqual("https://images.example.test/friend.png", snapshot.Users.Single(user => user.ExternalId == "42").Avatar!.Url);
        Assert.AreEqual("https://images.example.test/kids.png", snapshot.Users.Single(user => user.ExternalId == "43").Avatar!.Url);
    }

    [TestMethod]
    public async Task JellyfinUserAvatarsHaveIndependentImageTagsAndMissingImagesAreNotProbed()
    {
        using var handler = new ResponseHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/System/Info" => """{"Id":"server","Version":"latest"}""",
            "/Library/VirtualFolders" => "[]",
            "/Users" => """[{"Id":"one","Name":"Viewer","PrimaryImageTag":"avatar-tag"},{"Id":"two","Name":"No avatar"}]""",
            "/System/ActivityLog/Entries" => """{"Items":[],"TotalRecordCount":0}""",
            _ => throw new InvalidOperationException("Unexpected provider request")
        });
        using var http = new HttpClient(handler);
        var snapshot = await new JellyfinConnector(new PlatformHttp(http, new PlainSecrets()), NullLogger<JellyfinConnector>.Instance, FakeExceptionDiagnostics.Instance).ReadAsync(
            new()
            {
                Id = "j",
                Kind = ProviderKind.Jellyfin,
                BaseUrl = "https://server.example.test",
                ImportPlaybackReporting = false
            }, null, default);
        Assert.AreEqual("avatar-tag", snapshot.Users[0].Avatar!.Revision);
        Assert.AreEqual("Users/one/Images/Primary?tag=avatar-tag", snapshot.Users[0].Avatar!.Url);
        Assert.IsNull(snapshot.Users[1].Avatar);
        Assert.AreEqual(5, handler.Paths.Count);
    }
}
