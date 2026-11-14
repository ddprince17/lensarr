using System.Diagnostics;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class ImportAccountConcurrencyTests
{
    public TestContext TestContext { get; set; } = null!;

    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task UnlinkDuringProviderReadSurvivesStaleSnapshotAndCompletedSingleOrFullImport(bool singleConnection)
    {
        await using var fixture = new TestFixture();
        var target = await SeedAsync(fixture, singleConnection);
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
            var watch = Stopwatch.StartNew();
            var links = new PersonAccountService(fixture.Store, fixture.Gate);
            var separate = await links.UnlinkAsync(target.Id, "original", "admin", default).WaitAsync(TimeSpan.FromSeconds(5));
            TestContext.WriteLine($"Unlink completed in {watch.Elapsed.TotalMilliseconds:F3} ms while provider read remained held.");
            Assert.IsFalse(import.IsCompleted);
            await links.LinkAsync(Identity.For("plex", "independent"), "destination", "independent", "admin", default).WaitAsync(TimeSpan.FromSeconds(5));
            release.TrySetResult();
            await import.WaitAsync(TimeSpan.FromSeconds(10));
            await AssertDetachedAsync(fixture, target, separate.Id);
            Assert.AreEqual("destination", (await fixture.Store.ReadAsync<ExternalUser>(Identity.For("plex", "independent")))!.PersonId);
            Assert.IsFalse(separate.LibraryAccessConfirmed);
            Assert.IsFalse(separate.ReportEnabled);
            Assert.AreEqual(0, separate.AllowedLibraryIds.Length);
        }
        finally
        {
            release.TrySetResult();
        }
    }

    [TestMethod]
    public async Task UnlinkDuringArtworkReadReloadsDurableAccountBeforePreparingCommit()
    {
        await using var fixture = new TestFixture();
        var target = await SeedAsync(fixture, true);
        var images = new BarrierArtworkCache();
        fixture.Plex.Snapshot.Items[0].Poster = new("synthetic-poster");
        var sync = CreateSync(fixture, fixture.Store, new ArtworkSyncService(images, NullLogger<ArtworkSyncService>.Instance, FakeExceptionDiagnostics.Instance));
        var import = sync.RefreshConnectionAsync("plex", "admin", default);
        await images.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            var separate = await new PersonAccountService(fixture.Store, fixture.Gate).UnlinkAsync(target.Id, "original", "admin", default).WaitAsync(TimeSpan.FromSeconds(5));
            images.Release.TrySetResult();
            await import.WaitAsync(TimeSpan.FromSeconds(10));
            await AssertDetachedAsync(fixture, target, separate.Id);
        }
        finally
        {
            images.Release.TrySetResult();
        }
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AccountMutationWaitsThroughAtomicImportCommitAndCancelledWaitNeverExecutesLater(bool afterCommit)
    {
        await using var fixture = new TestFixture();
        var target = await SeedAsync(fixture, true);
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
        var import = CreateSync(fixture, store).RefreshConnectionAsync("plex", "admin", default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            var links = new PersonAccountService(fixture.Store, fixture.Gate);
            using var cancelled = new CancellationTokenSource();
            var abandoned = links.UnlinkAsync(target.Id, "original", "admin", cancelled.Token);
            Assert.IsFalse(abandoned.IsCompleted);
            cancelled.Cancel();
            await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => abandoned);
            Assert.AreEqual("original", (await fixture.Store.ReadAsync<ExternalUser>(target.Id))!.PersonId);
            Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "account.unlinked"));
            release.TrySetResult();
            await import.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.AreEqual("original", (await fixture.Store.ReadAsync<ExternalUser>(target.Id))!.PersonId, "Cancelled queued unlink must not execute after import releases ownership.");
            Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "account.unlinked"));
            var separate = await links.UnlinkAsync(target.Id, "original", "admin", default);
            await AssertDetachedAsync(fixture, target, separate.Id);
        }
        finally
        {
            release.TrySetResult();
        }
    }

    [TestMethod]
    public async Task CleanupOwnedRefreshNeverYieldsItsExclusiveClaimDuringProviderRead()
    {
        await using var fixture = new TestFixture();
        var target = await SeedAsync(fixture, true);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Plex.Read = async ct =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(ct);
            return fixture.Plex.Snapshot;
        };
        using (await fixture.Gate.EnterAsync())
        {
            var import = fixture.Sync.RefreshUnlockedAsync(default, trigger: "cleanup-review");
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            try
            {
                using var cancellation = new CancellationTokenSource();
                var unlink = new PersonAccountService(fixture.Store, fixture.Gate).UnlinkAsync(target.Id, "original", "admin", cancellation.Token);
                Assert.IsFalse(unlink.IsCompleted);
                cancellation.Cancel();
                await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => unlink);
                release.TrySetResult();
                await import.WaitAsync(TimeSpan.FromSeconds(10));
            }
            finally
            {
                release.TrySetResult();
            }
        }
        Assert.AreEqual("original", (await fixture.Store.ReadAsync<ExternalUser>(target.Id))!.PersonId);
    }

    [TestMethod]
    public async Task ConcurrentMergeAndSecondImportCannotEnterDuringExternalReadAndCancelWithoutMutatingState()
    {
        await using var fixture = new TestFixture();
        await SeedAsync(fixture, true);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Plex.Read = async ct =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(ct);
            return fixture.Plex.Snapshot;
        };
        var import = fixture.Sync.RefreshConnectionAsync("plex", "test", default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            using var cancellation = new CancellationTokenSource();
            var merge = fixture.Duplicates.MergeAsync("independent", "destination", null, "test", cancellation.Token);
            var secondImport = fixture.Sync.RefreshConnectionAsync("jf", "test", cancellation.Token);
            Assert.IsFalse(merge.IsCompleted);
            Assert.IsFalse(secondImport.IsCompleted);
            cancellation.Cancel();
            await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => merge);
            await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => secondImport);
            release.TrySetResult();
            await import.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.IsNull((await fixture.Store.ReadAsync<Person>("independent"))!.MergedIntoId);
            Assert.AreEqual("independent", (await fixture.Store.ReadAsync<ExternalUser>(Identity.For("plex", "independent")))!.PersonId);
        }
        finally
        {
            release.TrySetResult();
        }
    }

    private static SyncService CreateSync(TestFixture fixture, IReportingStore store, ArtworkSyncService? artwork = null) =>
        new(store, new CatalogService(store), fixture.Gate, [fixture.Plex, fixture.Jellyfin], new(false), fixture.SyncStatus,
            fixture.History, NullLogger<SyncService>.Instance, FakeExceptionDiagnostics.Instance, artwork);

    private static async Task<ExternalUser> SeedAsync(TestFixture fixture, bool sameConnection)
    {
        await fixture.InitializeAsync();
        await fixture.Store.WriteManyAsync([fixture.Connection("plex"), fixture.Connection("jf", ProviderKind.Jellyfin)]);
        await fixture.Store.WriteManyAsync([
            new Person { Id = "original", Name = "Original", NameOverridden = true, Email = "shared@example.test", ReportEnabled = true, LibraryAccessConfirmed = true, AllowedLibraryIds = ["*"] },
            new Person { Id = "independent", Name = "Independent", NameOverridden = true },
            new Person { Id = "destination", Name = "Destination", NameOverridden = true }
        ]);
        var connection = sameConnection ? "plex" : "jf";
        var target = new ExternalUser { Id = Identity.For(connection, "detach"), ConnectionId = connection, ExternalId = "detach", PersonId = "original", Name = "Detached account", Email = "shared@example.test" };
        var remaining = new ExternalUser { Id = Identity.For("plex", "remaining"), ConnectionId = "plex", ExternalId = "remaining", PersonId = "original", Name = "Remaining account" };
        var independent = new ExternalUser { Id = Identity.For("plex", "independent"), ConnectionId = "plex", ExternalId = "independent", PersonId = "independent", Name = "Independent account" };
        await fixture.Store.WriteManyAsync([target, remaining, independent]);
        var plex = fixture.Movie("plex", "film");
        var jellyfin = fixture.Movie("jf", "film");
        await fixture.SeedAsync(plex, jellyfin);
        var play = new PlayEvent
        {
            Id = "imported-detached-play",
            ExternalEventId = "imported-detached-play",
            ConnectionId = connection,
            MediaServerConnectionId = connection,
            ExternalItemId = "film",
            ExternalUserId = "detach",
            StartedAt = fixture.Now.AddDays(-1),
            ActiveSeconds = 1200,
            Evidence = EvidenceKind.DetailedSession
        };
        fixture.Plex.Snapshot = new ConnectorSnapshot
        {
            Items = [plex with { }],
            Users = sameConnection ? [target with { }, remaining with { }] : [remaining with { }],
            Events = sameConnection ? [play] : []
        };
        fixture.Jellyfin.Snapshot = new ConnectorSnapshot
        {
            Items = [jellyfin with { }],
            Users = sameConnection ? [] : [target with { }],
            Events = sameConnection ? [] : [play]
        };
        return target;
    }

    private static async Task AssertDetachedAsync(TestFixture fixture, ExternalUser target, string separate)
    {
        var current = (await fixture.Store.ReadAsync<ExternalUser>(target.Id))!;
        Assert.AreEqual(separate, current.PersonId);
        Assert.IsTrue(current.PersonLinkOverridden);
        Assert.IsNull((await fixture.Store.ReadAsync<Person>(separate))!.MergedIntoId);
        Assert.IsTrue((await fixture.Store.ReadAsync<Person>("original"))!.ReportEnabled);
        Assert.AreEqual("original", (await fixture.Store.ReadAsync<ExternalUser>(Identity.For("plex", "remaining")))!.PersonId);
        Assert.AreEqual("imported-detached-play", (await fixture.Queries.ActivityAsync(separate, new())).Items.Single().Id);
        Assert.AreEqual(0, (await fixture.Queries.ActivityAsync("original", new())).Items.Length);
    }
}
