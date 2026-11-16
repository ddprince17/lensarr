using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class PeopleBulkConcurrencyTests
{
    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task PreferencesCompleteDuringProviderReadAndSurviveImport(bool singleConnection)
    {
        await using var fixture = new TestFixture();
        await SeedAsync(fixture);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Plex.Read = async ct =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(ct);
            return fixture.Plex.Snapshot;
        };
        var import = singleConnection ? fixture.Sync.RefreshConnectionAsync("plex", "admin", default) : fixture.Sync.RefreshAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            var result = await new PersonPreferenceService(fixture.Store, fixture.Gate)
                .UpdateAsync(["person"], false, false, "admin", default).WaitAsync(TimeSpan.FromSeconds(1));
            Assert.AreEqual((1, 0), result);
            Assert.IsFalse(import.IsCompleted);
            release.TrySetResult();
            await import.WaitAsync(TimeSpan.FromSeconds(10));
            var person = (await fixture.Store.ReadAsync<Person>("person"))!;
            Assert.IsFalse(person.LibraryAccessConfirmed);
            Assert.IsFalse(person.ReportEnabled);
            Assert.AreEqual("Reviewed", person.Name);
            Assert.AreEqual("reviewed@example.test", person.Email);
            CollectionAssert.AreEqual(new[] { "plex:library" }, person.AllowedLibraryIds);
        }
        finally
        {
            release.TrySetResult();
        }
    }

    [TestMethod]
    public async Task PreferencesSavedDuringArtworkReadSurvivePreparationAndNewPeopleKeepDefaults()
    {
        await using var fixture = new TestFixture();
        await SeedAsync(fixture);
        var images = new BarrierArtworkCache();
        var item = fixture.Movie("plex", "film");
        item.Poster = new ArtworkReference("synthetic-poster");
        fixture.Plex.Snapshot.Items.Add(item);
        fixture.Plex.Snapshot.Users.Add(new ExternalUser
        {
            Id = Identity.For("plex", "fresh"),
            ConnectionId = "plex",
            ExternalId = "fresh",
            Name = "Fresh account"
        });
        var sync = new SyncService(fixture.Store, new CatalogService(fixture.Store), fixture.Gate, [fixture.Plex, fixture.Jellyfin], new(false), fixture.SyncStatus,
            fixture.History, NullLogger<SyncService>.Instance, FakeExceptionDiagnostics.Instance,
            new ArtworkSyncService(images, NullLogger<ArtworkSyncService>.Instance, FakeExceptionDiagnostics.Instance));
        var import = sync.RefreshConnectionAsync("plex", "admin", default);
        await images.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            await new PersonPreferenceService(fixture.Store, fixture.Gate).UpdateAsync(["person"], false, false, "admin", default).WaitAsync(TimeSpan.FromSeconds(1));
            images.Release.TrySetResult();
            await import.WaitAsync(TimeSpan.FromSeconds(10));
            var reviewed = (await fixture.Store.ReadAsync<Person>("person"))!;
            Assert.IsFalse(reviewed.ReportEnabled);
            Assert.IsFalse(reviewed.LibraryAccessConfirmed);
            var freshAccount = (await fixture.Store.ReadAsync<ExternalUser>(Identity.For("plex", "fresh")))!;
            var fresh = (await fixture.Store.ReadAsync<Person>(freshAccount.PersonId))!;
            Assert.IsFalse(fresh.ReportEnabled);
            Assert.IsFalse(fresh.LibraryAccessConfirmed);
            Assert.AreEqual(0, fresh.AllowedLibraryIds.Length);
        }
        finally
        {
            images.Release.TrySetResult();
        }
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PreferencesWaitThroughCanonicalCommitAndCancellationCannotExecuteLater(bool afterCommit)
    {
        await using var fixture = new TestFixture();
        await SeedAsync(fixture);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task Hold(CancellationToken ct)
        {
            entered.TrySetResult();
            return release.Task.WaitAsync(ct);
        }
        var store = new ImportBarrierStore(fixture.Store);
        if (afterCommit)
        {
            store.AfterSnapshotCommit = Hold;
        }
        else
        {
            store.BeforeSnapshotCommit = Hold;
        }
        var sync = new SyncService(store, new CatalogService(store), fixture.Gate, [fixture.Plex, fixture.Jellyfin], new(false), fixture.SyncStatus,
            fixture.History, NullLogger<SyncService>.Instance, FakeExceptionDiagnostics.Instance);
        var import = sync.RefreshConnectionAsync("plex", "admin", default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            using var cancellation = new CancellationTokenSource();
            var update = new PersonPreferenceService(store, fixture.Gate).UpdateAsync(["person"], false, false, "admin", cancellation.Token);
            Assert.IsFalse(update.IsCompleted);
            cancellation.Cancel();
            await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => update);
            release.TrySetResult();
            await import.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.IsTrue((await fixture.Store.ReadAsync<Person>("person"))!.ReportEnabled);
            Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "people.bulk_updated"));
            // A subsequent reviewed identity edit is read under the same ownership, not overwritten by an old selection snapshot.
            var person = (await fixture.Store.ReadAsync<Person>("person"))!;
            person.Email = "latest@example.test";
            await fixture.Store.WriteAsync(person);
            await new PersonPreferenceService(store, fixture.Gate).UpdateAsync(["person"], null, false, "admin", default);
            Assert.AreEqual("latest@example.test", (await fixture.Store.ReadAsync<Person>("person"))!.Email);
        }
        finally
        {
            release.TrySetResult();
        }
    }

    [TestMethod]
    public async Task ExclusiveCleanupOwnershipBlocksPreferences()
    {
        await using var fixture = new TestFixture();
        await SeedAsync(fixture);
        using (await fixture.Gate.EnterAsync())
        {
            using var cancellation = new CancellationTokenSource();
            var update = new PersonPreferenceService(fixture.Store, fixture.Gate).UpdateAsync(["person"], false, false, "admin", cancellation.Token);
            Assert.IsFalse(update.IsCompleted);
            cancellation.Cancel();
            await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => update);
        }
        Assert.IsTrue((await fixture.Store.ReadAsync<Person>("person"))!.ReportEnabled);
    }

    private static async Task SeedAsync(TestFixture fixture)
    {
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        await fixture.Store.WriteAsync(new Person
        {
            Id = "person",
            Name = "Reviewed",
            NameOverridden = true,
            Email = "reviewed@example.test",
            EmailOverridden = true,
            AllowedLibraryIds = ["plex:library"],
            LibraryAccessConfirmed = true,
            ReportEnabled = true
        });
        var user = new ExternalUser { Id = Identity.For("plex", "user"), ConnectionId = "plex", ExternalId = "user", PersonId = "person", Name = "Provider name" };
        await fixture.Store.WriteAsync(user);
        fixture.Plex.Snapshot = new ConnectorSnapshot { Users = [user with { }] };
    }
}
