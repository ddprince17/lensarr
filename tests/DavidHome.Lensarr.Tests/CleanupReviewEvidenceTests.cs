using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class CleanupReviewEvidenceTests
{
    [DataTestMethod]
    [DataRow("current")]
    [DataRow("keep")]
    [DataRow("protection")]
    [DataRow("uncertain")]
    [DataRow("fileChanged")]
    [DataRow("newCopy")]
    [DataRow("sharedFile")]
    [DataRow("playback")]
    [DataRow("aliasProtection")]
    public async Task IndexedSelectedMovieEvidencePreservesCanonicalSafety(string change)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, 2, secondRecipient: false);
        var key = batch.Targets[0].ItemKey;
        if (change == "keep")
        {
            await fixture.Store.WriteAsync(new KeepRequest { Id = "keep", ItemKey = key });
        }
        else if (change == "protection")
        {
            await fixture.Store.WriteAsync(new Protection { Id = "manual", Name = "Manual", ItemKey = key });
        }
        else if (change == "uncertain")
        {
            await fixture.Store.WriteAsync(new CleanupBatch { Id = "uncertain", Targets = [new() { ItemKey = key, Status = TargetStatus.Uncertain }] });
        }
        else if (change == "fileChanged")
        {
            var source = (await fixture.Store.ReadAsync<SourceItem>(batch.Targets[0].SourceItemIds[0]))!;
            await fixture.Store.WriteAsync(source with { Files = [new("/movies/changed.mkv", 999)] });
        }
        if (change is "newCopy" or "sharedFile")
        {
            var source = (await fixture.Store.ReadAsync<SourceItem>(batch.Targets[0].SourceItemIds[0]))!;
            var extra = source with
            {
                Id = "new-source",
                ExternalId = "new-source",
                ProviderIds = change == "newCopy" ? source.ProviderIds : new() { ["tmdb"] = "independent-title" },
                Files = change == "newCopy" ? [new("/movies/independent-copy.mkv", 1000)] : source.Files
            };
            await fixture.Store.WriteAsync(extra);
            await fixture.Catalog.ReconcileAsync();
        }
        if (change == "playback")
        {
            var source = (await fixture.Store.ReadAsync<SourceItem>(batch.Targets[0].SourceItemIds[0]))!;
            await fixture.Store.WriteAsync(new ExternalUser { Id = "viewer", ConnectionId = source.ConnectionId, ExternalId = "viewer", PersonId = "first", Name = "Viewer" });
            await fixture.Store.WriteAsync(new UsageCounter
            {
                Id = "played",
                ConnectionId = source.ConnectionId,
                ExternalItemId = source.ExternalId,
                ExternalUserId = "viewer",
                PlayCount = 1,
                LastPlayedAt = fixture.Now
            });
        }
        else if (change == "aliasProtection")
        {
            var identity = (await fixture.Store.ReadAsync<ContentIdentity>(CleanupScopes.ParentKey(key)))!;
            await fixture.Store.WriteAsync(identity with { Aliases = [.. identity.Aliases, "retained-title-alias"] });
            await fixture.Store.WriteAsync(new Protection { Id = "alias-rule", Name = "Alias rule", ItemKey = "retained-title-alias" });
        }
        var current = await fixture.Cleanup.PreviewSelectionsAsync(batch.Policy, batch.Targets.Select(target => target.ItemKey).ToArray(), default);
        var indexed = await ReadAsync(fixture, batch);
        Assert.AreEqual(2, indexed.Length);
        foreach (var target in batch.Targets)
        {
            var expected = current.Single(item => item.Metrics.Item.Key == target.ItemKey);
            var actual = indexed.Single(item => item.Metrics.Item.Key == target.ItemKey);
            Assert.AreEqual(expected.Eligible && expected.Metrics.Item.Fingerprint == target.Fingerprint, actual.Eligible, change);
            Assert.AreEqual(expected.Metrics.Item.Fingerprint, actual.Metrics.Item.Fingerprint);
        }
    }

    [DataTestMethod]
    [DataRow(CleanupScopeKind.WholeTitle)]
    [DataRow(CleanupScopeKind.Season)]
    [DataRow(CleanupScopeKind.Episode)]
    public async Task IndexedTvEvidenceKeepsExactParentLeafAndPhysicalScope(CleanupScopeKind kind)
    {
        await using var fixture = new TestFixture();
        var seed = await TvBrowseFixture.SeedAsync(fixture, 2, 3, unknown: false);
        var key = kind == CleanupScopeKind.WholeTitle ? seed.Roots[0] : CleanupScopes.Key(seed.Roots[0], 0, kind == CleanupScopeKind.Episode ? 1 : null);
        var scope = CleanupScopes.Resolve(await fixture.Catalog.ReadCatalogAsync(), key);
        var batch = new CleanupBatch
        {
            Id = "selected",
            Policy = new() { IncludeNeverPlayed = true },
            Targets = [new() { ItemKey = key, ParentTitleKey = scope.ParentTitleKey, Fingerprint = scope.Fingerprint, SourceItemIds = scope.Sources.Select(source => source.Id).ToArray(), ScopeKind = scope.ScopeKind }]
        };
        var expected = (await fixture.Cleanup.PreviewSelectionsAsync(batch.Policy, [key], default)).Single();
        var actual = (await ReadAsync(fixture, batch)).Single();
        Assert.AreEqual(expected.Eligible, actual.Eligible, string.Join(";", actual.Reasons));
        Assert.AreEqual(expected.Metrics.Item.Fingerprint, actual.Metrics.Item.Fingerprint);
        CollectionAssert.AreEquivalent(expected.Metrics.Item.AssetKeys, actual.Metrics.Item.AssetKeys);
        CollectionAssert.AreEquivalent(expected.Metrics.Item.Leaves.Select(leaf => leaf.Id).ToArray(), actual.Metrics.Item.Leaves.Select(leaf => leaf.Id).ToArray());
    }

    private static async Task<CleanupCandidate[]> ReadAsync(TestFixture fixture, CleanupBatch batch)
    {
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await ReportingDb.ConfigureAsync(connection, default);
        await using var transaction = connection.BeginTransaction(deferred: true);
        return await ReportingCleanupReview.ReadAsync(connection, transaction, batch, fixture.Now, default);
    }
}
