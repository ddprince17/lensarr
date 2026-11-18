using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class ProtectionRemovalTests
{
    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task RemovalWaitsForCanonicalImportOwnershipAndCancelledWaitCannotExecuteLater(bool afterCommit)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        var movie = fixture.Movie("plex");
        await fixture.SeedAsync(movie);
        var user = new ExternalUser { Id = Identity.For("plex", "user"), ConnectionId = "plex", ExternalId = "user", Name = "Synthetic viewer" };
        fixture.Plex.Snapshot = new() { CatalogComplete = true, Items = [movie], Users = [user] };
        await fixture.Store.WriteManyAsync(new[] { new Protection { Id = "remove", ItemKey = "unrelated" }, new Protection { Id = "cancelled", ItemKey = "unrelated" } });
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
        var sync = new SyncService(store, fixture.Catalog, fixture.Gate, [fixture.Plex], new(false), fixture.SyncStatus,
            fixture.History, NullLogger<SyncService>.Instance, fixture.Diagnostics, clock: fixture.Clock);
        var import = sync.RefreshConnectionAsync("plex", "admin", default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var removal = new ProtectionRemovalService(fixture.Store, fixture.Gate, fixture.Clock);
        Task? pending = null;
        try
        {
            using var cancellation = new CancellationTokenSource();
            var abandoned = removal.DeleteAsync("cancelled", "admin", cancellation.Token);
            pending = removal.DeleteAsync("remove", "admin", default);
            Assert.IsFalse(pending.IsCompleted);
            Assert.IsFalse(abandoned.IsCompleted);
            cancellation.Cancel();
            await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => abandoned);
            Assert.IsNotNull(await fixture.Store.ReadAsync<Protection>("remove"));
            Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "protection.deleted"));
        }
        finally
        {
            release.TrySetResult();
            await import.WaitAsync(TimeSpan.FromSeconds(10));
            if (pending is not null)
            {
                await pending.WaitAsync(TimeSpan.FromSeconds(5));
            }
        }
        Assert.IsNull(await fixture.Store.ReadAsync<Protection>("remove"));
        Assert.IsNotNull(await fixture.Store.ReadAsync<Protection>("cancelled"));
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "protection.deleted"));
    }

    [TestMethod]
    public async Task PhysicalCleanupRetainsOwnershipUntilItsProviderOperationCompletes()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        var movie = fixture.Movie("plex");
        await fixture.SeedAsync(movie);
        fixture.Plex.Snapshot = new() { CatalogComplete = true, Items = [movie] };
        fixture.Plex.Verified = [movie];
        var title = (await fixture.Catalog.ReadCatalogAsync()).Titles.Single();
        var batch = await fixture.Cleanup.CreateAsync("Synthetic plan", new() { IncludeNeverPlayed = true }, [title.Key], "admin", default);
        await fixture.Workflow.StartNoticesAsync(batch.Id, "admin", default);
        await fixture.Workflow.ConfirmNoticesAsync(batch.Id, "admin", default);
        await fixture.PrepareExecutionAsync(batch.Id);
        await fixture.Store.WriteAsync(new Protection { Id = "unrelated", ItemKey = "not-selected" });
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Plex.Delete = ct =>
        {
            entered.TrySetResult();
            return release.Task.WaitAsync(ct);
        };
        var execution = fixture.Cleanup.ExecuteAsync(batch.Id, "admin", default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var pending = new ProtectionRemovalService(fixture.Store, fixture.Gate, fixture.Clock).DeleteAsync("unrelated", "admin", default);
        try
        {
            Assert.IsFalse(pending.IsCompleted);
            Assert.IsNotNull(await fixture.Store.ReadAsync<Protection>("unrelated"));
            Assert.AreEqual(1, fixture.Plex.Deletes);
        }
        finally
        {
            release.TrySetResult();
            await execution.WaitAsync(TimeSpan.FromSeconds(10));
            await pending.WaitAsync(TimeSpan.FromSeconds(5));
        }
        Assert.IsNull(await fixture.Store.ReadAsync<Protection>("unrelated"));
    }

    [TestMethod]
    public async Task FailedAuditRollsBackCanonicalDeletionAndDerivedRuleMatches()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        await fixture.SeedAsync(fixture.Movie("plex"));
        var title = (await fixture.Catalog.ReadCatalogAsync()).Titles.Single();
        await fixture.Store.WriteAsync(new Protection { Id = "remove", ItemKey = title.Key });
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await using var trigger = connection.CreateCommand();
        trigger.CommandText = """
            CREATE TRIGGER reject_removal_audit BEFORE INSERT ON documents
            WHEN NEW.type='AuditEntry' AND json_extract(NEW.json,'$.action')='protection.deleted'
            BEGIN SELECT RAISE(ABORT,'synthetic audit failure'); END;
            """;
        await trigger.ExecuteNonQueryAsync();
        var removal = new ProtectionRemovalService(fixture.Store, fixture.Gate, fixture.Clock);
        await Assert.ThrowsExceptionAsync<SqliteException>(() => removal.DeleteAsync("remove", "admin", default));
        Assert.IsNotNull(await fixture.Store.ReadAsync<Protection>("remove"));
        CollectionAssert.AreEqual(new[] { title.Key + ":remove" }, await RowsAsync(connection, "SELECT title||':'||rule FROM reporting_protections WHERE rule='remove' ORDER BY title"));
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "protection.deleted"));
    }

    [TestMethod]
    public async Task ExactRemovalPreservesAliasManualOwnedAndPendingSharedTvProtection()
    {
        await using var fixture = new TestFixture();
        var seed = await TvBrowseFixture.SeedAsync(fixture, 2, 4, mirrors: true);
        var identity = (await fixture.Store.ReadAsync<ContentIdentity>(seed.Roots[1]))!;
        await fixture.Store.WriteAsync(identity with { Aliases = [.. identity.Aliases, "retained-alias"] });
        await fixture.Store.WriteManyAsync(new[]
        {
            new Protection { Id = "remove", Rule = new() { Kinds = [MediaKind.Series] } },
            new Protection { Id = "manual", ItemKey = "retained-alias" },
            new Protection { Id = "owned", ItemKey = seed.Roots[0] + "~tv~0", KeepRequestId = "accepted-keep" }
        });
        await fixture.Store.WriteAsync(new KeepRequest { Id = "pending", ItemKey = seed.Roots[0] + "~tv~1", Status = "pending" });
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        const string otherRules = "SELECT title||':'||rule FROM reporting_protections WHERE rule<>'remove' ORDER BY title,rule";
        var before = await RowsAsync(connection, otherRules);
        Assert.IsTrue(before.Any(row => row.EndsWith(":manual", StringComparison.Ordinal)));
        Assert.IsTrue(before.Any(row => row.EndsWith(":owned", StringComparison.Ordinal)));
        var pendingBefore = await RowsAsync(connection, "SELECT id||':'||item FROM reporting_cleanup_keeps ORDER BY id");
        await new ProtectionRemovalService(fixture.Store, fixture.Gate, fixture.Clock).DeleteAsync("remove", "admin", default);
        CollectionAssert.AreEqual(before, await RowsAsync(connection, otherRules));
        CollectionAssert.AreEqual(pendingBefore, await RowsAsync(connection, "SELECT id||':'||item FROM reporting_cleanup_keeps ORDER BY id"));
        Assert.AreEqual(0, (await RowsAsync(connection, "SELECT title FROM reporting_protections WHERE rule='remove'")).Length);
        Assert.AreEqual("accepted-keep", (await fixture.Store.ReadAsync<Protection>("owned"))!.KeepRequestId);
        Assert.AreEqual("pending", (await fixture.Store.ReadAsync<KeepRequest>("pending"))!.Status);
    }

    private static async Task<string[]> RowsAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var rows = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(reader.GetString(0));
        }
        return [.. rows];
    }
}
