using System.Text.Json;
using System.Xml.Linq;
using DavidHome.Lensarr.Integrations.Jellyfin;
using DavidHome.Lensarr.Integrations.Plex;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class ProviderLibraryAccessTests
{
    private const string Policy = """{"IsDisabled":false,"EnableMediaPlayback":true,"EnableAllFolders":true,"EnabledFolders":[],"BlockedTags":[],"AllowedTags":[],"BlockUnratedItems":[],"AccessSchedules":[],"BlockedMediaFolders":[],"EnableAllDevices":true,"EnableRemoteAccess":true}""";

    [TestMethod]
    public void JellyfinAllFoldersIncludesEmptyCatalogLibrariesWithoutNameMatching()
    {
        var result = ReadJellyfin(Policy);
        Assert.AreEqual(LibraryAccessStatus.Verified, result.Status);
        CollectionAssert.AreEquivalent(new[] { "one", "two" }, result.LibraryIds);
        Assert.AreEqual("server", result.ServerIdentity);
    }

    [TestMethod]
    public void JellyfinSelectedFoldersAndExplicitDenialAreDistinctFromMissingPolicy()
    {
        var result = ReadJellyfin(Policy.Replace("\"EnableAllFolders\":true", "\"EnableAllFolders\":false").Replace("\"EnabledFolders\":[]", "\"EnabledFolders\":[\"two\"]"));
        CollectionAssert.AreEqual(new[] { "two" }, result.LibraryIds);
        Assert.AreEqual(LibraryAccessStatus.Denied, ReadJellyfin(Policy.Replace("\"IsDisabled\":false", "\"IsDisabled\":true")).Status);
        Assert.AreEqual(LibraryAccessStatus.Unknown, ReadJellyfin("{}").Status);
        Assert.AreEqual(LibraryAccessStatus.Denied, ReadJellyfin(Policy.Replace("\"EnableAllFolders\":true", "\"EnableAllFolders\":false")).Status);
    }

    [TestMethod]
    public void JellyfinMalformedOptionalPoliciesAreUnknownWithoutThrowingOrInventingGrants()
    {
        var folders = Policy.Replace("\"EnableAllFolders\":true", "\"EnableAllFolders\":false").Replace("\"EnabledFolders\":[]", "\"EnabledFolders\":[7]");
        Assert.AreEqual(LibraryAccessStatus.Unknown, ReadJellyfin(folders).Status);
        Assert.AreEqual(LibraryAccessStatus.Unknown, ReadJellyfin(Policy.Replace("\"EnabledFolders\":[]", "\"EnabledFolders\":[],\"MaxParentalRating\":\"unsupported\"")).Status);
    }

    [DataTestMethod]
    [DataRow("\"BlockedTags\":[]", "\"BlockedTags\":[\"private\"]")]
    [DataRow("\"AllowedTags\":[]", "\"AllowedTags\":[\"children\"]")]
    [DataRow("\"AccessSchedules\":[]", "\"AccessSchedules\":[{}]")]
    [DataRow("\"EnableAllDevices\":true", "\"EnableAllDevices\":false")]
    [DataRow("\"EnableRemoteAccess\":true", "\"EnableRemoteAccess\":false")]
    [DataRow("\"BlockedMediaFolders\":[]", "\"BlockedMediaFolders\":[\"two\"]")]
    [DataRow("\"EnabledFolders\":[]", "\"EnabledFolders\":[],\"MaxParentalRating\":12")]
    public void JellyfinRestrictionsCannotBecomeWholeLibraryGrants(string before, string after)
    {
        var result = ReadJellyfin(Policy.Replace(before, after));
        Assert.AreEqual(LibraryAccessStatus.Unknown, result.Status);
        Assert.AreEqual(LibraryAccessReason.ContentRestricted, result.Reason);
        Assert.AreEqual(0, result.LibraryIds.Length);
    }

    [TestMethod]
    public void PlexUsesLocalSectionKeyNotCloudIdAndRequiresCompleteEvidence()
    {
        var share = XElement.Parse("""<SharedServer userID="7" machineIdentifier="server" allLibraries="0" pending="0"><Section id="cloud-id" key="two" shared="1"/><Section id="other-cloud-id" key="one" shared="0"/></SharedServer>""");
        var user = XElement.Parse("""<User id="7" filterAll="" filterMovies="" filterTelevision="" filterMusic="" filterPhotos=""/>""");
        var result = PlexLibraryAccess.Read(share, user, "server");
        Assert.AreEqual(LibraryAccessStatus.Verified, result.Status);
        CollectionAssert.AreEqual(new[] { "two" }, result.LibraryIds);
        Assert.AreEqual(LibraryAccessStatus.Unknown, PlexLibraryAccess.Read(share, null, "server").Status);
        Assert.AreEqual(LibraryAccessStatus.Unknown, PlexLibraryAccess.Read(share, user, "different-server").Status);
        share.RemoveNodes();
        Assert.AreEqual(LibraryAccessStatus.Unknown, PlexLibraryAccess.Read(share, user, "server").Status);
        share.SetAttributeValue("pending", "1");
        Assert.AreEqual(LibraryAccessStatus.Denied, PlexLibraryAccess.Read(share, user, "server").Status);
        share.SetAttributeValue("pending", "0");
        share.SetAttributeValue("allLibraries", "1");
        CollectionAssert.AreEqual(new[] { "*" }, PlexLibraryAccess.Read(share, user, "server").LibraryIds);
        user.SetAttributeValue("filterMovies", "contentRating=G");
        Assert.AreEqual(LibraryAccessReason.ContentRestricted, PlexLibraryAccess.Read(share, user, "server").Reason);
    }

    private static AccountLibraryAccess ReadJellyfin(string policy)
    {
        using var json = JsonDocument.Parse("{\"Id\":\"account\",\"Name\":\"Local\",\"Policy\":" + policy + "}");
        return JellyfinLibraryAccess.Read(new Connection { Id = "jf", Kind = ProviderKind.Jellyfin }, json.RootElement,
            new ProbeResult("server", "test", [new("one", "Movies", "movies"), new("two", "Movies", "movies")], []));
    }
}
