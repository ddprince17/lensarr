using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class PersonAccountTests
{
    [TestMethod]
    public async Task LinkingMovesOnlyTheSelectedAccountAndPreservesHistoryAndEntitlements()
    {
        await using var fixture = new TestFixture();
        await InitializeAsync(fixture);
        var links = new PersonAccountService(fixture.Store, fixture.Gate);

        await links.LinkAsync("account", "destination", "original", "admin", default);

        Assert.AreEqual("destination", (await fixture.Store.ReadAsync<ExternalUser>("account"))!.PersonId);
        Assert.AreEqual("original", (await fixture.Store.ReadAsync<ExternalUser>("other-account"))!.PersonId);
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<PlayEvent>()).Length);
        Assert.IsFalse((await fixture.Store.ReadAsync<Person>("destination"))!.ReportEnabled);
        var audit = (await fixture.Store.ReadAllAsync<AuditEntry>()).Single();
        Assert.AreEqual("account.linked", audit.Action);
        Assert.AreEqual("admin", audit.Actor);
        await links.LinkAsync("account", "destination", "destination", "admin", default);
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<AuditEntry>()).Length, "A duplicate link is a no-op.");
    }

    [TestMethod]
    public async Task UnlinkingCreatesAnIndependentProfileWithoutDeletingHistoryOrCopyingPermissions()
    {
        await using var fixture = new TestFixture();
        await InitializeAsync(fixture);
        await fixture.Store.WriteAsync(new LocalAccount { Id = "login", Username = "viewer", PersonId = "original" });
        var links = new PersonAccountService(fixture.Store, fixture.Gate);

        var independent = await links.UnlinkAsync("account", "original", "admin", default);

        Assert.AreNotEqual("original", independent.Id);
        Assert.AreEqual("Source viewer", independent.Name);
        Assert.AreEqual("source@example.test", independent.Email);
        Assert.IsFalse(independent.ReportEnabled);
        Assert.IsFalse(independent.LibraryAccessConfirmed);
        Assert.AreEqual(0, independent.AllowedLibraryIds.Length);
        Assert.AreEqual(independent.Id, (await fixture.Store.ReadAsync<ExternalUser>("account"))!.PersonId);
        Assert.AreEqual("original", (await fixture.Store.ReadAsync<LocalAccount>("login"))!.PersonId);
        Assert.IsTrue((await fixture.Store.ReadAsync<Person>("original"))!.ReportEnabled);
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<PlayEvent>()).Length);
        Assert.AreEqual("account.unlinked", (await fixture.Store.ReadAllAsync<AuditEntry>()).Single().Action);

        fixture.Plex.Snapshot = new ConnectorSnapshot { Users = [(await fixture.Store.ReadAsync<ExternalUser>("account"))! with { PersonId = "original" }] };
        await fixture.Sync.RefreshAsync();
        Assert.AreEqual(independent.Id, (await fixture.Store.ReadAsync<ExternalUser>("account"))!.PersonId, "An import must preserve the administrator's unlink adjustment.");
    }

    [TestMethod]
    public async Task StaleSelectionsAndMergedDestinationsCannotMoveAccounts()
    {
        await using var fixture = new TestFixture();
        await InitializeAsync(fixture);
        await fixture.Store.WriteAsync(new Person { Id = "alias", Name = "Merged", MergedIntoId = "destination" });
        var links = new PersonAccountService(fixture.Store, fixture.Gate);

        var staleLink = await Assert.ThrowsExceptionAsync<ReportingException>(() => links.LinkAsync("account", "destination", "stale", "admin", default));
        var staleUnlink = await Assert.ThrowsExceptionAsync<ReportingException>(() => links.UnlinkAsync("account", "destination", "admin", default));
        var merged = await Assert.ThrowsExceptionAsync<ReportingException>(() => links.LinkAsync("account", "alias", "original", "admin", default));
        var missing = await Assert.ThrowsExceptionAsync<ReportingException>(() => links.UnlinkAsync("missing", "original", "admin", default));

        Assert.AreEqual(409, staleLink.StatusCode);
        Assert.AreEqual(409, staleUnlink.StatusCode);
        Assert.AreEqual(400, merged.StatusCode);
        Assert.AreEqual(404, missing.StatusCode);
        Assert.AreEqual("original", (await fixture.Store.ReadAsync<ExternalUser>("account"))!.PersonId);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<AuditEntry>()).Length);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AccountsUnderMergedAliasesCountTowardsTheRemainingLinkedAccounts(bool detachAlias)
    {
        await using var fixture = new TestFixture();
        await InitializeAsync(fixture);
        await fixture.Store.WriteAsync((await fixture.Store.ReadAsync<Person>("original"))! with
        {
            MergedIntoId = "destination"
        });
        var detachedPersonId = detachAlias ? "original" : "destination";
        var remainingPersonId = detachAlias ? "destination" : "original";
        await fixture.Store.WriteAsync((await fixture.Store.ReadAsync<ExternalUser>("account"))! with
        {
            PersonId = detachedPersonId
        });
        await fixture.Store.WriteAsync((await fixture.Store.ReadAsync<ExternalUser>("other-account"))! with
        {
            PersonId = remainingPersonId
        });
        var links = new PersonAccountService(fixture.Store, fixture.Gate);

        var separate = await links.UnlinkAsync("account", "destination", "admin", default);

        Assert.AreEqual(separate.Id, (await fixture.Store.ReadAsync<ExternalUser>("account"))!.PersonId);
        Assert.AreEqual("destination", (await fixture.Store.ReadAsync<Person>("original"))!.MergedIntoId);
        Assert.AreEqual(remainingPersonId, (await fixture.Store.ReadAsync<ExternalUser>("other-account"))!.PersonId);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task TheLastLinkedAccountCannotBeDetachedEvenThroughAMergedAlias(bool mergedAlias)
    {
        await using var fixture = new TestFixture();
        await InitializeAsync(fixture);
        if (mergedAlias)
        {
            await fixture.Store.WriteAsync(new Person { Id = "alias", Name = "Merged", MergedIntoId = "destination" });
        }
        var account = (await fixture.Store.ReadAsync<ExternalUser>("account"))! with
        {
            PersonId = mergedAlias ? "alias" : "destination"
        };
        await fixture.Store.WriteAsync(account);
        var peopleCount = (await fixture.Store.ReadAllAsync<Person>()).Length;
        var links = new PersonAccountService(fixture.Store, fixture.Gate);

        var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => links.UnlinkAsync("account", "destination", "admin", default));

        Assert.AreEqual(409, error.StatusCode);
        StringAssert.Contains(error.Message, "at least one linked account");
        Assert.AreEqual(account.PersonId, (await fixture.Store.ReadAsync<ExternalUser>("account"))!.PersonId);
        Assert.AreEqual("original", (await fixture.Store.ReadAsync<ExternalUser>("other-account"))!.PersonId, "Accounts linked to other people must not bypass the guard.");
        Assert.AreEqual(peopleCount, (await fixture.Store.ReadAllAsync<Person>()).Length, "A rejected unlink must not create an empty or independent profile.");
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<PlayEvent>()).Length);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<AuditEntry>()).Length);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task FailedCommitsCannotPartiallyMoveAnAccountOrCreateAnIndependentProfile(bool unlink)
    {
        await using var fixture = new TestFixture();
        await InitializeAsync(fixture);
        var store = new FaultingReportingStore(fixture.Store) { CommitFailure = new IOException("Storage failure") };
        var links = new PersonAccountService(store, fixture.Gate);

        await Assert.ThrowsExceptionAsync<IOException>(async () =>
        {
            if (unlink)
            {
                await links.UnlinkAsync("account", "original", "admin", default);
            }
            else
            {
                await links.LinkAsync("account", "destination", "original", "admin", default);
            }
        });

        Assert.AreEqual("original", (await fixture.Store.ReadAsync<ExternalUser>("account"))!.PersonId);
        Assert.AreEqual(2, (await fixture.Store.ReadAllAsync<Person>()).Length);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<AuditEntry>()).Length);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ConcurrentUnlinksRetainOneAccountAndCreateOnlyOneIndependentProfile(bool differentAccounts)
    {
        await using var fixture = new TestFixture();
        await InitializeAsync(fixture);
        var links = new PersonAccountService(fixture.Store, fixture.Gate);
        async Task<Person?> AttemptAsync(string accountId)
        {
            try
            {
                return await links.UnlinkAsync(accountId, "original", "admin", default);
            }
            catch (ReportingException ex) when (ex.StatusCode == 409)
            {
                return null;
            }
        }

        var results = await Task.WhenAll(AttemptAsync("account"), AttemptAsync(differentAccounts ? "other-account" : "account"));

        Assert.AreEqual(1, results.Count(person => person is not null));
        Assert.AreEqual(3, (await fixture.Store.ReadAllAsync<Person>()).Length);
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<AuditEntry>()).Length);
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<ExternalUser>()).Count(account => account.PersonId == "original"));
    }

    private static async Task InitializeAsync(TestFixture fixture)
    {
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        await fixture.Store.WriteManyAsync([
            new Person { Id = "original", Name = "Reviewed owner", Email = "owner@example.test", ReportEnabled = true, LibraryAccessConfirmed = true, AllowedLibraryIds = ["*"] },
            new Person { Id = "destination", Name = "Destination" }
        ]);
        var user = new ExternalUser { Id = "account", ConnectionId = "plex", ExternalId = "42", PersonId = "original", Name = "Source viewer", Email = "source@example.test" };
        await fixture.Store.WriteManyAsync([user, user with { Id = "other-account", ExternalId = "43" }]);
        await fixture.Store.WriteAsync(new PlayEvent { Id = "event", ConnectionId = "plex", MediaServerConnectionId = "plex", ExternalUserId = "42", ExternalItemId = "movie", ExternalEventId = "event", StartedAt = fixture.Now });
    }
}
