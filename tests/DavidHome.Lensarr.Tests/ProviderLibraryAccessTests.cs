using System.Text.Json;
using System.Xml.Linq;
using DavidHome.Lensarr.Integrations;
using DavidHome.Lensarr.Integrations.Jellyfin;
using DavidHome.Lensarr.Integrations.Plex;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class ProviderLibraryAccessTests
{
    [TestMethod]
    public void PlexPolicyDiagnosticIdentifiesMissingAndConflictingFieldsWithoutRetainingValues()
    {
        var share = XElement.Parse("""<SharedServer allLibraries="0" filterAll="" filterMovies="" filterTelevision="" filterMusic=""><Section key="movies" shared="1"/></SharedServer>""");
        var user = XElement.Parse("""<User id="7"/>""");
        var missing = PlexLibraryAccess.Read(share, user, "server");
        Assert.AreEqual(LibraryAccessStatus.Unknown, missing.Status);
        Assert.AreEqual(LibraryAccessDiagnosticCode.MissingFields, missing.Diagnostic!.Code);
        CollectionAssert.AreEqual(new[] { "filterPhotos" }, missing.Diagnostic.Fields);
        share.SetAttributeValue("filterPhotos", "");
        user.SetAttributeValue("allLibraries", "1");
        var conflict = PlexLibraryAccess.Read(share, user, "server");
        Assert.AreEqual(LibraryAccessDiagnosticCode.ConflictingValue, conflict.Diagnostic!.Code);
        CollectionAssert.AreEqual(new[] { "allLibraries" }, conflict.Diagnostic.Fields);
        user.SetAttributeValue("allLibraries", null);
        user.SetAttributeValue("filterMovies", "private-provider-value");
        var restriction = PlexLibraryAccess.Read(share, user, "server");
        Assert.AreEqual(LibraryAccessReason.ContentRestricted, restriction.Reason);
        Assert.AreEqual(LibraryAccessDiagnosticCode.ContentRestriction, restriction.Diagnostic!.Code);
        Assert.IsFalse(JsonSerializer.Serialize(restriction).Contains("private-provider-value", StringComparison.Ordinal));
    }

    private const string Policy = """{"IsDisabled":false,"EnableMediaPlayback":true,"EnableAllFolders":true,"EnabledFolders":[],"BlockedTags":[],"AllowedTags":[],"BlockUnratedItems":[],"AccessSchedules":[],"BlockedMediaFolders":[],"EnableAllDevices":true,"EnableRemoteAccess":true}""";

    [TestMethod]
    public async Task SuccessfulPlexSyncCanReportAnAccountSpecificCatalogMismatchWithoutInventingAccess()
    {
        using var handler = new ResponseHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/api/users" => """<MediaContainer><User id="42" title="Friend"/></MediaContainer>""",
            "/api/home/users" => "<MediaContainer/>",
            "/api/servers/pms/shared_servers" => """<MediaContainer><SharedServer userID="42" allLibraries="0" filterAll="" filterMovies="" filterTelevision="" filterMusic="" filterPhotos=""><Section key="movies" shared="1"/><Section key="unsupported" shared="1"/></SharedServer></MediaContainer>""",
            _ => PlexImportPayloads.Read(request)
        });
        using var client = new HttpClient(handler);
        var connector = new PlexConnector(new PlatformHttp(client, new PlainSecrets()), new PlexUserDirectoryClient(client, new PlainSecrets()),
            NullLogger<PlexConnector>.Instance, FakeExceptionDiagnostics.Instance);
        var snapshot = await connector.ReadAsync(new Connection { Id = "plex", BaseUrl = "http://local.test", SecretCiphertext = "synthetic", PlexAccountSecretCiphertext = "synthetic-owner" }, null, default);
        Assert.IsTrue(snapshot.LibraryAccessComplete);
        var evidence = snapshot.LibraryAccess.Single(access => access.ExternalId == "42");
        Assert.AreEqual(LibraryAccessStatus.Unknown, evidence.Status);
        Assert.AreEqual("plexCatalog", evidence.Diagnostic!.Stage);
        Assert.AreEqual(LibraryAccessDiagnosticCode.SectionsOutsideCatalog, evidence.Diagnostic.Code);
        CollectionAssert.AreEqual(new[] { "Section.key" }, evidence.Diagnostic.Fields);
        Assert.IsFalse(evidence.LibraryIds.Contains("unsupported"));
    }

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

    [TestMethod]
    public void CurrentPlexSharePolicyMayOmitPendingAndCarryRestrictionFieldsOnTheShare()
    {
        // Whitelisted real response shape: explicit allLibraries and empty filter fields on SharedServer,
        // with shared section flags; pending and row machineIdentifier are absent.
        var share = XElement.Parse("""<SharedServer userID="7" allLibraries="1" filterAll="" filterMovies="" filterTelevision="" filterMusic="" filterPhotos=""><Section id="cloud-section" key="1" shared="1"/></SharedServer>""");
        var user = XElement.Parse("""<User id="7" title="Synthetic viewer"/>""");
        var access = PlexLibraryAccess.Read(share, user, "server");
        Assert.AreEqual(LibraryAccessStatus.Verified, access.Status);
        CollectionAssert.AreEqual(new[] { "*" }, access.LibraryIds);
        share.SetAttributeValue("pending", "unexpected");
        Assert.AreEqual(LibraryAccessStatus.Unknown, PlexLibraryAccess.Read(share, user, "server").Status);
        share.SetAttributeValue("pending", "1");
        Assert.AreEqual(LibraryAccessStatus.Denied, PlexLibraryAccess.Read(share, user, "server").Status);
        share.SetAttributeValue("pending", null);
        share.SetAttributeValue("allLibraries", "0");
        CollectionAssert.AreEqual(new[] { "1" }, PlexLibraryAccess.Read(share, user, "server").LibraryIds);
        user.SetAttributeValue("pending", "1");
        Assert.AreEqual(LibraryAccessStatus.Denied, PlexLibraryAccess.Read(share, user, "server").Status);
        user.SetAttributeValue("pending", null);
        user.SetAttributeValue("allLibraries", "1");
        Assert.AreEqual(LibraryAccessStatus.Unknown, PlexLibraryAccess.Read(share, user, "server").Status);
        user.SetAttributeValue("allLibraries", null);
        user.SetAttributeValue("filterMovies", "contentRating=G");
        Assert.AreEqual(LibraryAccessReason.ContentRestricted, PlexLibraryAccess.Read(share, user, "server").Reason);
        user.SetAttributeValue("filterMovies", null);
        share.SetAttributeValue("filterMovies", "contentRating=G");
        Assert.AreEqual(LibraryAccessReason.ContentRestricted, PlexLibraryAccess.Read(share, user, "server").Reason);
        share.SetAttributeValue("filterMovies", "");
        user.SetAttributeValue("restrictionProfile", "restricted-profile");
        Assert.AreEqual(LibraryAccessReason.ContentRestricted, PlexLibraryAccess.Read(share, user, "server").Reason);
        user.SetAttributeValue("restrictionProfile", null);
        share.SetAttributeValue("filterMusic", null);
        Assert.AreEqual(LibraryAccessStatus.Unknown, PlexLibraryAccess.Read(share, user, "server").Status);
        share.SetAttributeValue("filterMusic", "");
        user.SetAttributeValue("restricted", "1");
        Assert.AreEqual(LibraryAccessStatus.Unknown, PlexLibraryAccess.Read(share, user, "server").Status);
        user.SetAttributeValue("restricted", "0");
        share.SetAttributeValue("machineIdentifier", "different-server");
        Assert.AreEqual(LibraryAccessStatus.Unknown, PlexLibraryAccess.Read(share, user, "server").Status);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task NormalPlexDirectoryReadsCurrentSharePolicyAndKeepsRestrictiveSecondaryViews(bool restrictedHomeView)
    {
        using var handler = new ResponseHandler(request =>
        {
            Assert.AreEqual("lensarr-plex", request.Headers.GetValues("X-Plex-Client-Identifier").Single());
            Assert.AreEqual("Lensarr", request.Headers.GetValues("X-Plex-Product").Single());
            return request.RequestUri!.AbsolutePath switch
            {
                "/api/v2/user" => """{"id":42,"username":"Synthetic owner"}""",
                "/api/v2/resources" => """[{"name":"Owned PMS","owned":true,"clientIdentifier":"server","provides":"server","connections":[]}]""",
                "/api/users" => """<MediaContainer><User id="7" title="Synthetic friend" restricted="0" filterAll="" filterMovies="" filterTelevision="" filterMusic="" filterPhotos=""><Server machineIdentifier="server" allLibraries="1" pending="0"/></User></MediaContainer>""",
                "/api/home/users" when restrictedHomeView => """<MediaContainer><User id="7" title="Synthetic friend" restricted="1" restrictionProfile="restricted-profile"/></MediaContainer>""",
                "/api/servers/server/shared_servers" => """<MediaContainer><SharedServer userID="7" allLibraries="1" filterAll="" filterMovies="" filterTelevision="" filterMusic="" filterPhotos=""><Section id="cloud-section" key="1" shared="1"/></SharedServer></MediaContainer>""",
                _ => "<MediaContainer/>"
            };
        });
        using var client = new HttpClient(handler);
        var directory = await new PlexUserDirectoryClient(client, new PlainSecrets()).ReadAsync(new Connection
        {
            Id = "plex",
            SecretCiphertext = "synthetic-owner-token"
        }, "server", default);
        var access = directory.Users["7"].LibraryAccess!;
        Assert.AreEqual(restrictedHomeView ? LibraryAccessStatus.Unknown : LibraryAccessStatus.Verified, access.Status);
        Assert.AreEqual(restrictedHomeView ? LibraryAccessReason.ContentRestricted : LibraryAccessReason.None, access.Reason);
        Assert.AreEqual(5, handler.Paths.Count, "No additional per-user permission requests.");
    }

    [TestMethod]
    public async Task PlexFriendRetainedWithoutServerShareIsDeniedManagedIncompletePolicyRemainsUnknown()
    {
        using var handler = new ResponseHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/api/v2/user" => "{\"id\":42,\"username\":\"Owner\"}",
            "/api/v2/resources" => "[{\"name\":\"Owned PMS\",\"owned\":true,\"clientIdentifier\":\"server\",\"provides\":\"server\",\"connections\":[]}]",
            "/api/users" => "<MediaContainer><User id=\"7\" title=\"Friend\"/><User id=\"8\" title=\"Managed\" restricted=\"1\"/></MediaContainer>",
            _ => "<MediaContainer/>"
        });
        using var client = new HttpClient(handler);
        var directory = await new PlexUserDirectoryClient(client, new PlainSecrets()).ReadAsync(new Connection
        {
            Id = "plex",
            SecretCiphertext = "synthetic-owner-token"
        }, "server", default);
        Assert.AreEqual(LibraryAccessStatus.Denied, directory.Users["7"].LibraryAccess!.Status);
        Assert.IsNull(directory.Users["8"].LibraryAccess);
        Assert.AreEqual(LibraryAccessStatus.Verified, directory.Owner.LibraryAccess!.Status);
        Assert.AreEqual(5, handler.Paths.Count, "Permission parsing must not introduce per-user requests.");
    }

    private static AccountLibraryAccess ReadJellyfin(string policy)
    {
        using var json = JsonDocument.Parse("{\"Id\":\"account\",\"Name\":\"Local\",\"Policy\":" + policy + "}");
        return JellyfinLibraryAccess.Read(new Connection { Id = "jf", Kind = ProviderKind.Jellyfin }, json.RootElement,
            new ProbeResult("server", "test", [new("one", "Movies", "movies"), new("two", "Movies", "movies")], []));
    }
}
