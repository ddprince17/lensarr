using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class CleanupPlanOwnershipTests
{
    [DataTestMethod]
    [DataRow(BatchStatus.Draft, true)]
    [DataRow(BatchStatus.Notices, true)]
    [DataRow(BatchStatus.Waiting, true)]
    [DataRow(BatchStatus.Ready, true)]
    [DataRow(BatchStatus.Queued, true)]
    [DataRow(BatchStatus.Executing, true)]
    [DataRow(BatchStatus.Completed, false)]
    [DataRow(BatchStatus.Cancelled, false)]
    public async Task CanonicalLifecycleWritesMaintainAllActiveOwners(BatchStatus status, bool owns)
    {
        await using var fixture = new TestFixture();
        var scopes = await ScopesAsync(fixture);
        var batch = Batch("first", scopes, status);
        await fixture.Store.WriteAsync(batch);
        var store = new SqliteCleanupPlanOwnership(fixture.DatabasePath);
        var conflicts = await store.CheckAsync(scopes, default);
        Assert.AreEqual(owns ? 1 : 0, conflicts.Length);
        if (owns)
        {
            Assert.AreEqual("first", conflicts.Single().OwningPlanId);
            Assert.AreEqual(1, conflicts.Single().OwnerCount);
        }
        await fixture.Store.WriteAsync(new CleanupCancellation { Id = batch.Id, Revision = batch.Revision });
        Assert.AreEqual(status == BatchStatus.Executing ? 1 : 0, (await store.CheckAsync(scopes, default)).Length);
        batch.Status = BatchStatus.Cancelled;
        await fixture.Store.WriteAsync(batch);
        Assert.AreEqual(0, (await store.CheckAsync(scopes, default)).Length);
    }

    [TestMethod]
    public async Task ExistingDuplicatesRemainVisibleAndAtomicCreationRejectsTheEntireSelection()
    {
        await using var fixture = new TestFixture();
        var scopes = await ScopesAsync(fixture, 2);
        await fixture.Store.WriteAsync(Batch("first", [scopes[0]]));
        await fixture.Store.WriteAsync(Batch("second", [scopes[0]]));
        var store = new SqliteCleanupPlanOwnership(fixture.DatabasePath);
        var conflicts = await store.CheckAsync(scopes, default);
        Assert.AreEqual(1, conflicts.Length);
        Assert.AreEqual(2, conflicts[0].OwnerCount);
        Assert.AreEqual("first", conflicts[0].OwningPlanId);
        var rejected = Batch("new", scopes);
        var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => store.CreateAsync(rejected, scopes, "admin", default));
        Assert.AreEqual(409, error.StatusCode);
        Assert.AreEqual(2, error.CleanupPlans!.Single().OwnerCount);
        Assert.IsNull(await fixture.Store.ReadAsync<CleanupBatch>("new"));
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<AuditEntry>()).Length);
        await store.CreateAsync(Batch("disjoint", [scopes[1]]), [scopes[1]], "admin", default);
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(audit => audit.Action == "batch.created"));
    }

    [TestMethod]
    public async Task AliasAndPhysicalReferencesCannotBypassOwnershipButDisjointCopiesDoNotConflict()
    {
        await using var fixture = new TestFixture();
        var scopes = await ScopesAsync(fixture, 2);
        await fixture.Store.WriteAsync(Batch("first", [scopes[0]]));
        var store = new SqliteCleanupPlanOwnership(fixture.DatabasePath);
        Assert.AreEqual(0, (await store.CheckAsync([scopes[1]], default)).Length);
        var alias = scopes[1] with { Aliases = [scopes[0].Key] };
        Assert.AreEqual(1, (await store.CheckAsync([alias], default)).Length);
        var shared = scopes[1] with { FileReferenceKeys = scopes[0].FileReferenceKeys };
        Assert.AreEqual(1, (await store.CheckAsync([shared], default)).Length);
    }

    [TestMethod]
    public async Task InitialCatchUpIsBoundedResumableAndCreationFailsClosedUntilComplete()
    {
        await using var fixture = new TestFixture();
        var scopes = await ScopesAsync(fixture, 2);
        await fixture.Store.WriteManyAsync(Enumerable.Range(0, 7).Select(index => Batch($"old-{index}", [scopes[0]])));
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM cleanup_plan_scopes; DELETE FROM cleanup_plan_resources; UPDATE cleanup_plan_index SET after_id='',high_id='old-6',ready=0 WHERE id=1";
        await command.ExecuteNonQueryAsync();
        var store = new SqliteCleanupPlanOwnership(fixture.DatabasePath);
        Assert.IsFalse((await store.CheckAsync([scopes[1]], default)).Single().IndexReady);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => store.CreateAsync(Batch("new", [scopes[1]]), [scopes[1]], "admin", default));
        Assert.IsFalse(await store.CatchUpAsync(3, default));
        command.CommandText = "SELECT count(DISTINCT batch) FROM cleanup_plan_scopes";
        Assert.AreEqual(3L, await command.ExecuteScalarAsync());
        var old = (await fixture.Store.ReadAsync<CleanupBatch>("old-1"))!;
        old.Status = BatchStatus.Cancelled;
        await fixture.Store.WriteAsync(old);
        await fixture.Store.WriteAsync(Batch("new-after-highwater", [scopes[0]]));
        Assert.IsFalse(await new SqliteCleanupPlanOwnership(fixture.DatabasePath).CatchUpAsync(3, default));
        Assert.IsTrue(await store.CatchUpAsync(3, default));
        Assert.AreEqual(7, (await store.CheckAsync([scopes[0]], default)).Single().OwnerCount);
        Assert.AreEqual(0, (await store.CheckAsync([scopes[1]], default)).Length);
        Assert.IsTrue(await store.CatchUpAsync(3, default));
    }

    [TestMethod]
    public async Task IndependentWritersHaveOneWinnerAndFailedAuditRollsBackAllClaims()
    {
        await using var fixture = new TestFixture();
        var scopes = await ScopesAsync(fixture, 2);
        async Task<bool> CreateAsync(string id)
        {
            try
            {
                await new SqliteCleanupPlanOwnership(fixture.DatabasePath).CreateAsync(Batch(id, [scopes[0]]), [scopes[0]], "admin", default);
                return true;
            }
            catch (ReportingException exception) when (exception.StatusCode == 409)
            {
                return false;
            }
        }
        var results = await Task.WhenAll(CreateAsync("first"), CreateAsync("second"));
        Assert.AreEqual(1, results.Count(created => created));
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<AuditEntry>()).Length);
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "CREATE TRIGGER abort_new_audit BEFORE INSERT ON documents WHEN NEW.type='AuditEntry' BEGIN SELECT RAISE(ABORT,'synthetic rollback'); END";
        await command.ExecuteNonQueryAsync();
        var store = new SqliteCleanupPlanOwnership(fixture.DatabasePath);
        await Assert.ThrowsExceptionAsync<SqliteException>(() => store.CreateAsync(Batch("rollback", [scopes[1]]), [scopes[1]], "admin", default));
        Assert.IsNull(await fixture.Store.ReadAsync<CleanupBatch>("rollback"));
        Assert.AreEqual(0, (await store.CheckAsync([scopes[1]], default)).Length);
    }

    [TestMethod]
    public async Task RealTvScopesPreserveWholeSeasonEpisodeAndDisjointSiblingParity()
    {
        await using var fixture = new TestFixture();
        await TvBrowseFixture.SeedAsync(fixture, 1, 3, unknown: false);
        var catalog = await fixture.Catalog.ReadCatalogAsync();
        var root = catalog.Titles.Single();
        var members = root.Leaves.OrderBy(leaf => leaf.SeasonNumber).ThenBy(leaf => leaf.EpisodeNumber).ToArray();
        var first = CleanupScopes.Resolve(catalog, CleanupScopes.Key(root.Key, members[0].SeasonNumber!.Value, members[0].EpisodeNumber));
        var second = CleanupScopes.Resolve(catalog, CleanupScopes.Key(root.Key, members[1].SeasonNumber!.Value, members[1].EpisodeNumber));
        var season = CleanupScopes.Resolve(catalog, CleanupScopes.Key(root.Key, members[0].SeasonNumber!.Value));
        await fixture.Store.WriteAsync(Batch("episode", [first]));
        var store = new SqliteCleanupPlanOwnership(fixture.DatabasePath);
        Assert.AreEqual(0, (await store.CheckAsync([second], default)).Length);
        Assert.AreEqual(1, (await store.CheckAsync([season], default)).Length);
        Assert.AreEqual(1, (await store.CheckAsync([CleanupScopes.Resolve(catalog, root.Key)], default)).Length);
        var metadata = await ReportingCleanupOwnershipForTestAsync(fixture, [first.Key, second.Key, season.Key, root.Key]);
        Assert.IsTrue(metadata.ContainsKey(first.Key));
        Assert.IsFalse(metadata.ContainsKey(second.Key));
        Assert.IsTrue(metadata.ContainsKey(season.Key));
        Assert.IsTrue(metadata.ContainsKey(root.Key));
    }

    [TestMethod]
    public async Task OwnerDetailsUseBoundedPagesAndRejectStaleContinuation()
    {
        await using var fixture = new TestFixture();
        var scopes = await ScopesAsync(fixture);
        await fixture.Store.WriteManyAsync(Enumerable.Range(0, 30).Select(index => Batch($"plan-{index:D2}", scopes)));
        var store = new SqliteCleanupPlanOwnership(fixture.DatabasePath);
        var first = await store.OwnersAsync(scopes[0].Key, new() { PageSize = 25 }, default);
        Assert.AreEqual(25, first.Items.Length);
        Assert.IsTrue(first.HasMore);
        var next = await store.OwnersAsync(scopes[0].Key, new() { PageSize = 25, Cursor = first.NextCursor }, default);
        Assert.AreEqual(5, next.Items.Length);
        Assert.IsFalse(next.HasMore);
        await fixture.Store.WriteAsync(Batch("plan-00", scopes, BatchStatus.Cancelled));
        var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => store.OwnersAsync(scopes[0].Key, new() { Cursor = first.NextCursor }, default));
        Assert.AreEqual(409, error.StatusCode);
    }

    private static async Task<Dictionary<string, CleanupPlanConflict>> ReportingCleanupOwnershipForTestAsync(TestFixture fixture, string[] keys)
    {
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await using var transaction = connection.BeginTransaction(deferred: true);
        return await ReportingCleanupOwnership.ReadAsync(connection, transaction, keys, default);
    }

    internal static CleanupBatch Batch(string id, CatalogTitle[] scopes, BatchStatus status = BatchStatus.Draft) => new()
    {
        Id = id, Name = id, Revision = 1, Status = status,
        Targets = [.. scopes.Select(scope => new CleanupTarget
        {
            ItemKey = scope.Key, Title = scope.Title, Fingerprint = scope.Fingerprint, ScopeKind = scope.ScopeKind,
            SeasonNumber = scope.SeasonNumber, EpisodeNumber = scope.EpisodeNumber,
            SourceItemIds = scope.Sources.Select(source => source.Id).ToArray(),
            EpisodeSourceItemIds = scope.Leaves.Where(source => source.Kind == MediaKind.Episode).Select(source => source.Id).ToArray(),
            AssetKeys = scope.AssetKeys, FileReferenceKeys = scope.FileReferenceKeys
        })]
    };

    internal static async Task<CatalogTitle[]> ScopesAsync(TestFixture fixture, int count = 1)
    {
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        await fixture.SeedAsync(Enumerable.Range(0, count).Select(index => fixture.Movie("plex", index.ToString(), index.ToString()) with
        {
            Files = [new MediaFile($"/movies/{index}/movie-{index}.mkv", 1000)]
        }).ToArray());
        var catalog = await fixture.Catalog.ReadCatalogAsync();
        return catalog.Titles.OrderBy(title => title.Key).Select(title => CleanupScopes.Resolve(catalog, title.Key)).ToArray();
    }
}
