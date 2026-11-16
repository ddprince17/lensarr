using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class LibraryAccessReconciliationTests
{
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
