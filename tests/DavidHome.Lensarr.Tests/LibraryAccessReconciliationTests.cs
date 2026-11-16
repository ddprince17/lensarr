using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class LibraryAccessReconciliationTests
{
    [TestMethod]
    public async Task PlexOwnerCloudAliasDoesNotDuplicateAccountPermissionEvidence()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await LibraryAccessHttpTests.SeedAsync(fixture.Store);
        var owner = (await fixture.Store.ReadAsync<ExternalUser>("plex-account"))!;
        await fixture.Store.WriteAsync(owner with { ExternalId = "1", ProviderAccountId = "42" });
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM reporting_accounts WHERE account='plex-account'";
        Assert.AreEqual(2L, await command.ExecuteScalarAsync(), "Both native and cloud identities must remain available for attribution.");
        var view = await fixture.LibraryAccess.ReadAsync("person", default);
        Assert.AreEqual(2, view.Sources.Length, "One Plex account and one Jellyfin account, without counting a cloud alias twice.");
        Assert.AreEqual(2, view.Libraries.Length);
        Assert.AreEqual(LibraryAccessStatus.Verified, view.Status);
    }

    [TestMethod]
    public async Task NonPermissionProvidersAreNotApplicableAndDoNotTurnKnownDenialIntoUnknown()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await LibraryAccessHttpTests.SeedAsync(fixture.Store);
        foreach (var kind in new[] { ProviderKind.Seerr, ProviderKind.Tautulli })
        {
            var id = kind.ToString();
            await fixture.Store.WriteAsync(new Connection { Id = id, Name = id, Kind = kind, Enabled = true });
            await fixture.Store.WriteAsync(new ExternalUser { Id = id + "-account", ConnectionId = id, ExternalId = "7", PersonId = "person", Name = "Viewer" });
        }
        var view = await fixture.LibraryAccess.ReadAsync("person", default);
        Assert.AreEqual(LibraryAccessStatus.Verified, view.Status);
        foreach (var source in view.Sources.Where(source => source.Provider is ProviderKind.Seerr or ProviderKind.Tautulli))
        {
            Assert.AreEqual(LibraryAccessStatus.NotApplicable, source.Status);
            Assert.AreEqual(LibraryAccessReason.NotApplicable, source.Reason);
            Assert.IsNull(source.VerifiedAt);
        }
        foreach (var evidence in await fixture.Store.ReadAllAsync<AccountLibraryAccess>())
        {
            await fixture.Store.WriteAsync(evidence with { Status = LibraryAccessStatus.Denied, LibraryIds = [], Reason = LibraryAccessReason.NoLibraries });
        }
        var person = (await fixture.Store.ReadAsync<Person>("person"))!;
        await fixture.Store.WriteAsync(person with { LibraryGrants = [], AllowedLibraryIds = [], LibraryAccessConfirmed = false });
        view = await fixture.LibraryAccess.ReadAsync("person", default);
        Assert.AreEqual(LibraryAccessStatus.Denied, view.Status);
        Assert.AreEqual(2, view.Sources.Count(source => source.Status == LibraryAccessStatus.NotApplicable));
    }

    [TestMethod]
    public async Task MissingObservationStalenessAndContentRestrictionRemainDistinct()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await using var fixture = new TestFixture(clock);
        await fixture.InitializeAsync();
        await LibraryAccessHttpTests.SeedAsync(fixture.Store);
        await fixture.Store.DeleteAsync<AccountLibraryAccess>("plex-account");
        var view = await fixture.LibraryAccess.ReadAsync("person", default);
        Assert.AreEqual(LibraryAccessReason.NotObserved, view.Sources.Single(source => source.Provider == ProviderKind.Plex).Reason);
        Assert.AreEqual(LibraryAccessStatus.Verified, view.Status, "An unobserved identity must not erase independent verified access.");
        clock.Now = clock.Now.AddHours(25);
        view = await fixture.LibraryAccess.ReadAsync("person", default);
        Assert.AreEqual(LibraryAccessReason.Stale, view.Sources.Single(source => source.Provider == ProviderKind.Jellyfin).Reason);
        var access = (await fixture.Store.ReadAsync<AccountLibraryAccess>("jf-account"))!;
        await fixture.Store.WriteAsync(access with { Status = LibraryAccessStatus.Unknown, Reason = LibraryAccessReason.ContentRestricted });
        view = await fixture.LibraryAccess.ReadAsync("person", default);
        Assert.AreEqual(LibraryAccessReason.ContentRestricted, view.Sources.Single(source => source.Provider == ProviderKind.Jellyfin).Reason);
    }

    [TestMethod]
    public async Task AliasAccountReadsAndUnlinkRemoveOnlyTheirOwnConnectionGrant()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await LibraryAccessHttpTests.SeedAsync(fixture.Store);
        await fixture.Store.WriteAsync(new Person { Id = "alias", Name = "Alias", MergedIntoId = "person" });
        var jf = (await fixture.Store.ReadAsync<ExternalUser>("jf-account"))!;
        await fixture.Store.WriteAsync(jf with { PersonId = "alias" });
        var view = await fixture.LibraryAccess.ReadAsync("person", default);
        Assert.AreEqual(2, view.Sources.Length);
        var separate = await new PersonAccountService(fixture.Store, fixture.Gate, fixture.Clock).UnlinkAsync("plex-account", "person", "admin", default);
        var retained = (await fixture.Store.ReadAsync<Person>("person"))!;
        CollectionAssert.AreEqual(new[] { "jf:movies" }, retained.AllowedLibraryIds);
        Assert.IsTrue(retained.ReportEnabled);
        Assert.AreEqual("person@example.test", retained.Email);
        Assert.IsNotNull(retained.LibraryAccessInvalidatedAt);
        Assert.AreEqual(separate.Id, (await fixture.Store.ReadAsync<ExternalUser>("plex-account"))!.PersonId);
        var detached = (await fixture.Store.ReadAsync<Person>(separate.Id))!;
        Assert.AreEqual(LibraryAccessMode.Automatic, detached.LibraryAccess!.Mode);
        CollectionAssert.AreEqual(new[] { "plex:movies" }, detached.AllowedLibraryIds);
        Assert.IsFalse(detached.ReportEnabled);
        var aliased = await fixture.LibraryAccess.ReadAsync("person", default);
        Assert.AreEqual(1, aliased.Sources.Length);
    }

    [TestMethod]
    public async Task AccessOnlyMutationDoesNotReplayAccountsEventsOrDailyUsageAndRollbackIsAtomic()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await LibraryAccessHttpTests.SeedAsync(fixture.Store);
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TRIGGER no_account_replay BEFORE DELETE ON reporting_accounts BEGIN SELECT RAISE(ABORT,'account replay'); END;
            CREATE TRIGGER no_event_replay BEFORE DELETE ON reporting_events BEGIN SELECT RAISE(ABORT,'event replay'); END;
            CREATE TRIGGER no_usage_replay BEFORE DELETE ON reporting_daily BEGIN SELECT RAISE(ABORT,'usage replay'); END;
            """;
        await command.ExecuteNonQueryAsync();
        var original = (await fixture.Store.ReadAsync<Person>("person"))!;
        var access = await fixture.LibraryAccess.ReadAsync("person", default);
        await fixture.LibraryAccess.SaveAsync("person", original.Name, original.Email, original.ReportEnabled,
            new(LibraryAccessMode.Manual, ["plex:movies"], access.Revision), null, false, "admin", default);
        var saved = (await fixture.Store.ReadAsync<Person>("person"))!;
        Assert.AreEqual(1, saved.AllowedLibraryIds.Length);
        command.CommandText = """
            CREATE TRIGGER fail_permission_commit BEFORE UPDATE ON documents WHEN NEW.type='Person'
            BEGIN SELECT RAISE(ABORT,'synthetic permission rollback'); END;
            """;
        await command.ExecuteNonQueryAsync();
        var auditCount = (await fixture.Store.ReadAllAsync<AuditEntry>()).Length;
        access = await fixture.LibraryAccess.ReadAsync("person", default);
        await Assert.ThrowsExceptionAsync<SqliteException>(() => fixture.LibraryAccess.SaveAsync("person", "Must roll back", "changed@example.test", false,
            new(LibraryAccessMode.Manual, [], access.Revision), null, false, "admin", default));
        Assert.AreEqual(ModelJson.Change(saved).Json, ModelJson.Change((await fixture.Store.ReadAsync<Person>("person"))!).Json);
        Assert.AreEqual(auditCount, (await fixture.Store.ReadAllAsync<AuditEntry>()).Length);
    }
}
