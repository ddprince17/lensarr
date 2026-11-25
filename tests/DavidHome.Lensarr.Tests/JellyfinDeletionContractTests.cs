using System.Net;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Integrations;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class JellyfinDeletionContractTests
{
    [TestMethod]
    public async Task AuthenticatedApiKeyRejectsUserScopedLookupWhileUserTokenCanReadIt()
    {
        using var key = new JellyfinDeletionContractFixture();
        var failure = await Assert.ThrowsExceptionAsync<PlatformResponseException>(() => key.Http.GetAsync(key.Connection,
            "Items/" + JellyfinDeletionContractFixture.ItemId, default));
        Assert.AreEqual(HttpStatusCode.BadRequest, failure.ProviderStatusCode);
        using var collection = await key.Http.GetAsync(key.Connection,
            "Items?ids=" + JellyfinDeletionContractFixture.ItemId + "&enableUserData=false", default);
        Assert.AreEqual(JellyfinDeletionContractFixture.ItemId, collection.RootElement.GetProperty("Items")[0].GetProperty("Id").GetString());
        using var user = new JellyfinDeletionContractFixture(apiKey: false);
        using var result = await user.Http.GetAsync(user.Connection, "Items/" + JellyfinDeletionContractFixture.ItemId, default);
        Assert.AreEqual(JellyfinDeletionContractFixture.ItemId, result.RootElement.GetProperty("Id").GetString());
    }

    [TestMethod]
    public async Task ApiKeyInventoryUsesExactCollectionLookupAndIndependentCompleteMembership()
    {
        using var fixture = new JellyfinDeletionContractFixture { UnrelatedItems = 300 };
        var result = await fixture.Connector.ReadForDeletionAsync(fixture.Connection, fixture.Captured, default);
        Assert.AreEqual(JellyfinDeletionContractFixture.ItemId, result.Single().ExternalId);
        Assert.IsTrue(result.Single().ItemDeletionVerified);
        Assert.AreEqual(1, fixture.Requests.Count(path => path.StartsWith("/Items?ids=", StringComparison.Ordinal)));
        Assert.AreEqual(2, fixture.Requests.Count(path => path.Contains("parentId=", StringComparison.Ordinal) && !path.Contains("ids=", StringComparison.Ordinal)));
    }

    [TestMethod]
    [DataRow("missing")]
    [DataRow("ambiguous")]
    [DataRow("opposite")]
    public async Task MissingAmbiguousOrOppositeLibraryCannotBeProvenByIdsFilter(string membership)
    {
        using var fixture = new JellyfinDeletionContractFixture { Membership = membership };
        var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Connector.ReadForDeletionAsync(fixture.Connection, fixture.Captured, default));
        StringAssert.Contains(error.Message, "library");
        Assert.IsTrue(fixture.Requests.Any(path => path.StartsWith("/Items?ids=", StringComparison.Ordinal)));
    }

    [TestMethod]
    [DataRow("missing")]
    [DataRow("wrong")]
    [DataRow("duplicate")]
    public async Task ExactLookupRejectsMissingWrongAndDuplicateRows(string problem)
    {
        using var fixture = new JellyfinDeletionContractFixture
        {
            MissingId = problem == "missing", WrongId = problem == "wrong", DuplicateId = problem == "duplicate"
        };
        var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Connector.ReadForDeletionAsync(fixture.Connection, fixture.Captured, default));
        StringAssert.Contains(error.Message, "original item");
    }

    [TestMethod]
    public async Task FreshMovedFileIsReturnedForTheExistingFingerprintFenceRatherThanReusingCapturedPath()
    {
        using var fixture = new JellyfinDeletionContractFixture { CurrentPath = "/fixture/moved/movie.mkv" };
        var result = await fixture.Connector.ReadForDeletionAsync(fixture.Connection, fixture.Captured, default);
        Assert.AreNotEqual(fixture.Captured.Files.Single().Path, result.Single().Files.Single().Path);
        Assert.AreEqual(fixture.CurrentPath, result.Single().Files.Single().Path);
    }
}
