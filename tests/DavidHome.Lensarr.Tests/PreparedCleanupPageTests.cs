using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class PreparedCleanupPageTests
{
    [DataTestMethod]
    [DataRow("grouped")]
    [DataRow("seasons")]
    [DataRow("episodes")]
    public async Task PreparedProofsMatchFreshCanonicalAdmission(string view)
    {
        await using var fixture = new TestFixture();
        await TvBrowseFixture.SeedAsync(fixture, 1, 3, mirrors: true, unknown: false);
        var policy = new CleanupPolicy { IncludeNeverPlayed = true };
        var page = await new SqliteTvDiscoveryQueries(fixture.DatabasePath).ReadAsync(view, new(), policy, default);
        foreach (var hit in page.Items)
        {
            var prepared = hit.PreparedSelection!;
            var fresh = (await fixture.Cleanup.PreviewSelectionsAsync(policy, [hit.Key], default)).Single();
            Assert.IsTrue(prepared.Complete, string.Join("; ", prepared.Candidate.Reasons));
            Assert.IsTrue(fresh.Eligible, string.Join("; ", fresh.Reasons));
            Assert.AreEqual(fresh.Metrics.Item.Fingerprint, prepared.Candidate.Metrics.Item.Fingerprint);
            CollectionAssert.AreEquivalent(fresh.Metrics.Item.AssetKeys, prepared.AssetKeys);
            foreach (var child in prepared.EpisodeFingerprints)
            {
                var admitted = (await fixture.Cleanup.PreviewSelectionsAsync(policy, [child.Key], default)).Single();
                Assert.IsTrue(admitted.Eligible);
                Assert.AreEqual(admitted.Metrics.Item.Fingerprint, child.Value);
            }
        }
    }

    [TestMethod]
    public async Task ClosedSharedFileParentDoesNotGrantInvalidChildProofsAndChildrenFilterBeforeCounts()
    {
        await using var fixture = new TestFixture();
        var seed = await TvBrowseFixture.SeedAsync(fixture, 1, 3, unknown: false);
        await fixture.Store.WriteAsync(seed.Episodes[1] with { Files = seed.Episodes[0].Files });
        var policy = new CleanupPolicy { IncludeNeverPlayed = true };
        var query = new SqliteTvDiscoveryQueries(fixture.DatabasePath);
        var parent = (await query.ReadAsync("grouped", new(), policy, default)).Items.Single().PreparedSelection!;
        Assert.IsTrue(parent.Complete);
        CollectionAssert.AreEquivalent(new[] { CleanupScopes.Key(seed.Roots[0], 0, 3) }, parent.EpisodeFingerprints.Keys.ToArray());
        var children = await query.ReadAsync("episodes", new() { PageSize = 1 }, policy, default);
        Assert.AreEqual(1L, children.TotalCount);
        Assert.AreEqual(3, children.Items.Single().EpisodeNumber);
        Assert.IsFalse(children.HasMore);
        var shown = await query.ReadAsync("episodes", new() { ShowBlocked = true }, policy, default);
        Assert.IsTrue(shown.Items.Where(hit => hit.EpisodeNumber is 1 or 2).All(hit => !hit.CanReview &&
            hit.PreparedSelection!.Candidate.Reasons.Any(reason => reason.Contains("unselected", StringComparison.Ordinal))));
    }

    [TestMethod]
    public async Task UnknownParentSizeRemainsReadOnlyContextWithoutExcludingIndependentlyValidChildren()
    {
        await using var fixture = new TestFixture();
        var seed = await TvBrowseFixture.SeedAsync(fixture, 1, 2, unknown: false);
        await fixture.Store.WriteAsync(seed.Episodes[1] with { Files = [new("/movies/show-0/1.mkv", null)] });
        var policy = new CleanupPolicy { IncludeNeverPlayed = true, MinimumSizeBytes = 500 };
        var query = new SqliteTvDiscoveryQueries(fixture.DatabasePath);
        var parent = (await query.ReadAsync("grouped", new(), policy, default)).Items.Single();
        Assert.IsNull(parent.Eligibility.PolicyEligible);
        Assert.IsFalse(parent.CanReview);
        var children = await query.ReadAsync("episodes", new() { PageSize = 1 }, policy, default);
        Assert.AreEqual(1L, children.TotalCount);
        var child = children.Items.Single();
        Assert.AreEqual(1, child.EpisodeNumber);
        Assert.IsNull(child.Eligibility.AncestorPolicyEligible);
        Assert.IsTrue(child.CanReview);
        var fresh = (await fixture.Cleanup.PreviewSelectionsAsync(policy, [child.Key], default)).Single();
        Assert.IsTrue(fresh.Eligible, string.Join("; ", fresh.Reasons));
        Assert.AreEqual(fresh.Metrics.Item.Fingerprint, child.PreparedSelection!.Candidate.Metrics.Item.Fingerprint);
    }

    [TestMethod]
    public async Task FrozenWholeParentRejectsNewInventoryAtDraftAdmission()
    {
        await using var fixture = new TestFixture();
        var seed = await TvBrowseFixture.SeedAsync(fixture, 1, 2, unknown: false);
        var policy = new CleanupPolicy { IncludeNeverPlayed = true };
        var query = new SqliteTvDiscoveryQueries(fixture.DatabasePath);
        var proof = (await query.ReadAsync("grouped", new(), policy, default)).Items.Single().PreparedSelection!;
        var expected = new Dictionary<string, string> { [proof.Key] = proof.Candidate.Metrics.Item.Fingerprint };
        var admitted = await fixture.Cleanup.CreateAsync("unchanged", policy, [proof.Key], "admin", default, expected);
        Assert.AreEqual(2, admitted.Targets.Single().EpisodeSourceItemIds.Length);
        await fixture.Store.WriteAsync(seed.Episodes[0] with
        {
            Id = "new-episode",
            ExternalId = "new-episode",
            EpisodeNumber = 3,
            Files = [new("/movies/show-0/new.mkv", 1000)]
        });
        var changed = await Assert.ThrowsExceptionAsync<ReportingException>(() =>
            fixture.Cleanup.CreateAsync("stale", policy, [proof.Key], "admin", default, expected));
        StringAssert.Contains(changed.Message, "inventory changed");
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<CleanupBatch>()).Length);
        Assert.AreEqual(0, fixture.Plex.Deletes);
    }
}
