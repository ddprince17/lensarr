using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class PersonDuplicateReviewTests
{
    [TestMethod]
    public async Task SuggestionsUseNormalizedProfileAndAccountEmailsAndRemainBoundedAndSearchable()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        await fixture.Store.WriteManyAsync(Enumerable.Range(0, 6).Select(index => new Person
        {
            Id = "person-" + index,
            Name = "Profile " + index,
            Email = index == 0 ? " SAME@EXAMPLE.TEST " : null
        }));
        await fixture.Store.WriteManyAsync(Enumerable.Range(1, 5).Select(index => new ExternalUser
        {
            Id = "account-" + index,
            ConnectionId = "plex",
            ExternalId = index.ToString(),
            PersonId = "person-" + index,
            Name = "Account " + index,
            Email = "same@example.test"
        }));
        var first = await fixture.DuplicateQueries.ReadAsync(new() { PageSize = 2 });
        var second = await fixture.DuplicateQueries.ReadAsync(new() { PageSize = 2, Cursor = first.NextCursor });
        var third = await fixture.DuplicateQueries.ReadAsync(new() { PageSize = 2, Cursor = second.NextCursor });

        Assert.IsTrue(first.HasMore);
        Assert.IsTrue(second.HasMore);
        Assert.IsFalse(third.HasMore);
        Assert.AreEqual(5, first.Items.Concat(second.Items).Concat(third.Items).Select(match => match.First.Id).Distinct().Count());
        Assert.AreEqual("same@example.test", first.Items[0].Email);
        Assert.AreEqual(1, (await fixture.DuplicateQueries.ReadAsync(new() { Search = "Profile 3" })).Items.Length);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.DuplicateQueries.ReadAsync(new() { Cursor = "invalid" }));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.DuplicateQueries.ReadAsync(new() { PageSize = 101 }));
        await fixture.Store.InitializeAsync();
        Assert.AreEqual(5, (await fixture.DuplicateQueries.ReadAsync(new())).Items.Length, "Metadata is rebuilt for existing databases without a playback rebuild.");
    }

    [TestMethod]
    public async Task ReviewedMergesKeepDestinationPreferencesAndHistoryAndRevalidateTheSharedEmail()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteManyAsync([new Person { Id = "source", Name = "Source", Email = "alex@example.test", ReportEnabled = true,
            AllowedLibraryIds = ["*"], LibraryAccessConfirmed = true }, new Person { Id = "target", Name = "Keep this", Email = "ALEX@example.test" }]);
        await fixture.Store.WriteAsync(new ExternalUser { Id = "account", ConnectionId = "plex", ExternalId = "1", PersonId = "source", Email = "alex@example.test" });
        await fixture.Store.WriteAsync(new PlayEvent { Id = "play", ConnectionId = "plex", ExternalUserId = "1" });
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Duplicates.MergeAsync("source", "target", "changed@example.test", "admin", default));
        Assert.IsNull((await fixture.Store.ReadAsync<Person>("source"))!.MergedIntoId);

        await fixture.Duplicates.MergeAsync("source", "target", "alex@example.test", "admin", default);

        Assert.AreEqual("target", (await fixture.Store.ReadAsync<Person>("source"))!.MergedIntoId);
        Assert.AreEqual("target", (await fixture.Store.ReadAsync<ExternalUser>("account"))!.PersonId);
        var target = (await fixture.Store.ReadAsync<Person>("target"))!;
        Assert.AreEqual("Keep this", target.Name);
        Assert.IsFalse(target.ReportEnabled);
        Assert.IsFalse(target.LibraryAccessConfirmed);
        Assert.AreEqual(0, target.AllowedLibraryIds.Length);
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<PlayEvent>()).Length);
        Assert.AreEqual(0, (await fixture.DuplicateQueries.ReadAsync(new())).Items.Length);
        var stale = await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Duplicates.MergeAsync("source", "target", "alex@example.test", "admin", default));
        Assert.AreEqual(409, stale.StatusCode);
    }

    [TestMethod]
    public async Task KeepSeparateFindsOtherPairsAndLinkingTheLastAccountLeavesNoEmptyDuplicate()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteManyAsync([new Person { Id = "a", Name = "A", Email = "same@example.test" },
            new Person { Id = "b", Name = "B", Email = "same@example.test" }, new Person { Id = "c", Name = "C", Email = "same@example.test" }]);
        await fixture.Duplicates.KeepSeparateAsync("a", "b", "same@example.test", "admin", default);
        await fixture.Duplicates.KeepSeparateAsync("a", "c", "same@example.test", "admin", default);
        var remaining = (await fixture.DuplicateQueries.ReadAsync(new())).Items.Single();
        CollectionAssert.AreEquivalent(new[] { "b", "c" }, new[] { remaining.First.Id, remaining.Second.Id });

        await fixture.Store.WriteAsync(new ExternalUser { Id = "one", ConnectionId = "plex", ExternalId = "1", PersonId = "b", Name = "B" });
        await new PersonAccountService(fixture.Store, fixture.Gate).LinkAsync("one", "c", "b", "admin", default);
        Assert.AreEqual("c", (await fixture.Store.ReadAsync<Person>("b"))!.MergedIntoId);
        Assert.IsTrue((await fixture.Store.ReadAsync<ExternalUser>("one"))!.PersonLinkOverridden);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task FailedReviewsCannotPartiallyMergeProfilesOrPersistDecisions(bool keepSeparate)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteManyAsync([new Person { Id = "source", Name = "Source", Email = "same@example.test" },
            new Person { Id = "target", Name = "Target", Email = "same@example.test" }]);
        await fixture.Store.WriteAsync(new ExternalUser { Id = "account", ConnectionId = "plex", ExternalId = "1", PersonId = "source" });
        var duplicates = new PersonDuplicateService(new FaultingReportingStore(fixture.Store) { CommitFailure = new IOException("Storage failure") }, fixture.Gate);

        await Assert.ThrowsExceptionAsync<IOException>(async () =>
        {
            if (keepSeparate)
            {
                await duplicates.KeepSeparateAsync("source", "target", "same@example.test", "admin", default);
            }
            else
            {
                await duplicates.MergeAsync("source", "target", "same@example.test", "admin", default);
            }
        });

        Assert.IsNull((await fixture.Store.ReadAsync<Person>("source"))!.MergedIntoId);
        Assert.AreEqual("source", (await fixture.Store.ReadAsync<ExternalUser>("account"))!.PersonId);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<PersonDuplicateDecision>()).Length);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<AuditEntry>()).Length);
    }
}
