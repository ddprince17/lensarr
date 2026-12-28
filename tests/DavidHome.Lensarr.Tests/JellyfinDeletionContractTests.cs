using System.Net;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Core;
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
    public async Task ApiKeyInventoryUsesExactCollectionLookupAndIndependentLibrarySearch()
    {
        using var fixture = new JellyfinDeletionContractFixture { UnrelatedItems = 300 };
        var result = (await fixture.Connector.ReadForDeletionAsync(fixture.Connection, fixture.Captured, default)).Items.ToArray();
        Assert.AreEqual(JellyfinDeletionContractFixture.ItemId, result.Single().ExternalId);
        Assert.IsTrue(result.Single().ItemDeletionVerified);
        Assert.AreEqual(1, fixture.Requests.Count(path => path.StartsWith("/Items?ids=", StringComparison.Ordinal)));
        Assert.AreEqual(0, fixture.Requests.Count(path => path.Contains("parentId=", StringComparison.Ordinal) && !path.Contains("ids=", StringComparison.Ordinal) && !path.Contains("searchTerm=", StringComparison.Ordinal)));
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
            MissingId = problem == "missing",
            WrongId = problem == "wrong",
            DuplicateId = problem == "duplicate"
        };
        var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Connector.ReadForDeletionAsync(fixture.Connection, fixture.Captured, default));
        StringAssert.Contains(error.Message, "original item");
    }

    [TestMethod]
    public async Task FreshMovedFileIsReturnedForTheExistingFingerprintFenceRatherThanReusingCapturedPath()
    {
        using var fixture = new JellyfinDeletionContractFixture { CurrentPath = "/fixture/moved/movie.mkv" };
        var result = (await fixture.Connector.ReadForDeletionAsync(fixture.Connection, fixture.Captured, default)).Items.ToArray();
        Assert.AreNotEqual(fixture.Captured.Files.Single().Path, result.Single().Files.Single().Path);
        Assert.AreEqual(fixture.CurrentPath, result.Single().Files.Single().Path);
    }
    [TestMethod]
    public async Task PositiveScopedMovieSearchProvesMembershipWithoutEnumeratingUnrelatedItems()
    {
        using var fixture = new JellyfinDeletionContractFixture { SearchFindsItem = true, UnrelatedItems = 10000 };
        var result = (await fixture.Connector.ReadForDeletionAsync(fixture.Connection, fixture.Captured, default)).Items.ToArray();
        Assert.AreEqual(1, result.Length);
        Assert.AreEqual(3, fixture.Requests.Count);
        Assert.AreEqual(1, fixture.Requests.Count(path => path.Contains("searchTerm=", StringComparison.Ordinal)));
        Assert.IsFalse(fixture.Requests.Any(path => path.Contains("parentId=", StringComparison.Ordinal) && !path.Contains("searchTerm=", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task SearchMissStopsVerificationWithoutEnumeratingTheLibrary()
    {
        using var fixture = new JellyfinDeletionContractFixture { SearchFindsItem = false, UnrelatedItems = 300 };
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Connector.ReadForDeletionAsync(fixture.Connection, fixture.Captured, default));
        Assert.AreEqual(3, fixture.Requests.Count);
        Assert.AreEqual(0, fixture.Requests.Count(path => path.Contains("parentId=", StringComparison.Ordinal) && !path.Contains("searchTerm=", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task ScopedSearchCannotAcceptAnItemFromTheOppositeLibraryEvenThoughIdsBypassParentId()
    {
        using var fixture = new JellyfinDeletionContractFixture { SearchFindsItem = true, Membership = "opposite" };
        var failure = await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Connector.ReadForDeletionAsync(fixture.Connection, fixture.Captured, default));
        StringAssert.Contains(failure.Message, "library");
    }

    [TestMethod]
    public async Task AChangedTypeInTheFreshLibraryProofStopsVerification()
    {
        using var fixture = new JellyfinDeletionContractFixture { SearchFindsItem = true, SearchReturnsWrongType = true };
        var failure = await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Connector.ReadForDeletionAsync(fixture.Connection, fixture.Captured, default));
        StringAssert.Contains(failure.Message, "changed item type");
    }

    [TestMethod]
    public async Task TargetedJellyfinMembershipDoesNotHideAnotherPlexTitleReferencingTheSharedFile()
    {
        using var provider = new JellyfinDeletionContractFixture { SearchFindsItem = true };
        var fresh = (await provider.Connector.ReadForDeletionAsync(provider.Connection, provider.Captured, default)).Items.Single();
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex") with { SharedMediaGroupId = "reviewed-sharing" });
        await fixture.Store.WriteAsync(fixture.Connection("jellyfin", ProviderKind.Jellyfin) with { SharedMediaGroupId = "reviewed-sharing" });
        fresh = fresh with { FirstObservedAt = fixture.Now.AddYears(-2), SourceAddedAt = fixture.Now.AddYears(-3), LastObservedAt = fixture.Now };
        var plex = fixture.Movie("plex") with { Files = fresh.Files };
        await fixture.SeedAsync(plex, fresh);
        var before = (await fixture.Cleanup.PreviewAsync(new() { IncludeNeverPlayed = true })).Single();
        Assert.IsTrue(before.Eligible, string.Join("; ", before.Reasons));
        await fixture.SeedAsync(fixture.Movie("plex", "another", "456") with { Files = fresh.Files, Title = "Another logical movie" });
        var candidate = (await fixture.Cleanup.PreviewAsync(new() { IncludeNeverPlayed = true })).Single(item => item.Metrics.Item.Sources.Any(source => source.Id == fresh.Id));
        Assert.IsFalse(candidate.Eligible);
        Assert.IsTrue(candidate.Reasons.Any(reason => reason.Contains("referenced by another title", StringComparison.Ordinal)));
        Assert.AreEqual(0, fixture.Plex.Deletes + fixture.Jellyfin.Deletes);
    }

    [TestMethod]
    public async Task FuzzySearchDoesNotProveAnotherItemsMembership()
    {
        using var fixture = new JellyfinDeletionContractFixture { SearchFindsItem = true, SearchReturnsOtherItem = true, UnrelatedItems = 300 };
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Connector.ReadForDeletionAsync(fixture.Connection, fixture.Captured, default));
        Assert.AreEqual(3, fixture.Requests.Count);
    }

    [TestMethod]
    [DataRow("Renamed & escaped / ? title")]
    [DataRow("")]
    public async Task FreshNameIsEscapedAndMissingNameStopsVerification(string name)
    {
        using var fixture = new JellyfinDeletionContractFixture { CurrentName = name, SearchFindsItem = true };
        if (name.Length == 0)
        {
            await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Connector.ReadForDeletionAsync(fixture.Connection, fixture.Captured, default));
            Assert.AreEqual(2, fixture.Requests.Count);
        }
        else
        {
            Assert.AreEqual(1, (await fixture.Connector.ReadForDeletionAsync(fixture.Connection, fixture.Captured, default)).Items.Count);
            var search = fixture.Requests.Single(path => path.Contains("searchTerm=", StringComparison.Ordinal));
            StringAssert.Contains(search, "searchTerm=" + Uri.EscapeDataString(name));
        }
    }

    [TestMethod]
    public async Task IgnoredSearchStopsAtTheFirstIncompletePage()
    {
        using var fixture = new JellyfinDeletionContractFixture { IgnoreSearch = true, UnrelatedItems = 300 };
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Connector.ReadForDeletionAsync(fixture.Connection, fixture.Captured, default));
        Assert.AreEqual(3, fixture.Requests.Count);
        Assert.AreEqual(1, fixture.Requests.Count(path => path.Contains("searchTerm=", StringComparison.Ordinal)));
    }

}
