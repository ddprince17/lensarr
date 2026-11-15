using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class PreparedCleanupPageTests
{
    [DataTestMethod]
    [DataRow("grouped")]
    [DataRow("series")]
    [DataRow("seasons")]
    [DataRow("episodes")]
    public async Task PreparedProofsMatchFreshCanonicalAdmission(string view)
    {
        await using var fixture = new TestFixture();
        await TvBrowseFixture.SeedAsync(fixture, 1, 3, mirrors: true, unknown: false);
        await fixture.Store.WriteAsync(fixture.Connection("unrelated"));
        var policy = new CleanupPolicy { IncludeNeverPlayed = true };
        var page = await new SqliteTvDiscoveryQueries(fixture.DatabasePath).ReadAsync(view, new(), policy, default);
        foreach (var hit in page.Items)
        {
            var prepared = hit.PreparedSelection!;
            Assert.IsFalse(prepared.SourceLabels.ContainsKey("unrelated"), "Proof metadata must be bounded to the selected inventory's connections.");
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

    [DataTestMethod]
    [DataRow("grouped", 1)]
    [DataRow("seasons", 1)]
    [DataRow("episodes", 5)]
    public async Task PendingChildKeepIsAppliedBeforeGlobalAndScopedPaging(string view, int expected)
    {
        await using var fixture = new TestFixture();
        var seed = await TvBrowseFixture.SeedAsync(fixture, 2, 3, unknown: false);
        var policy = new CleanupPolicy { IncludeNeverPlayed = true };
        var query = new SqliteTvDiscoveryQueries(fixture.DatabasePath);
        await fixture.Store.WriteAsync(new KeepRequest
        {
            Id = "new-child-keep",
            ItemKey = CleanupScopes.Key(seed.Roots[0], 0, 1),
            Status = "pending"
        });
        var request = new ListingRequest { PageSize = 1 };
        var page = await query.ReadAsync(view, request, policy, default);
        Assert.AreEqual((long)expected, page.TotalCount);
        Assert.IsTrue(page.Items.Single().CanReview);
        var shown = await query.ReadAsync(view, request with { ShowBlocked = true }, policy, default);
        Assert.IsFalse(shown.Items.Single().CanReview);
        Assert.IsTrue(shown.Items.Single().PreparedSelection!.Candidate.Reasons.Any(reason => reason.Contains("keep", StringComparison.OrdinalIgnoreCase)));
        var scoped = await query.ReadAsync(view, request with { TitleKey = seed.Roots[0] }, policy, default);
        Assert.AreEqual(view == "episodes" ? 2L : 0L, scoped.TotalCount);
        if (page.HasMore)
        {
            var next = await query.ReadAsync(view, request with { Cursor = page.NextCursor }, policy, default);
            Assert.AreEqual(page.TotalCount, next.TotalCount);
            Assert.AreNotEqual(page.Items.Single().Key, next.Items.Single().Key);
            Assert.IsTrue(next.Items.Single().CanReview);
        }
    }

    [DataTestMethod]
    [DataRow("Season 1", "season", 1)]
    [DataRow("Season 0", "season", 0)]
    [DataRow("s1e3", "episode", 1)]
    [DataRow("s0e3", "episode", 0)]
    public async Task BareNumberSearchInGroupedViewPreparesItsActualChildCandidates(string search, string kind, int season)
    {
        await using var fixture = new TestFixture();
        await TvBrowseFixture.SeedAsync(fixture, 1, 35, unknown: false);
        var page = await new SqliteTvDiscoveryQueries(fixture.DatabasePath).ReadAsync("grouped",
            new ListingRequest { Search = search, PageSize = 1 }, new CleanupPolicy { IncludeNeverPlayed = true }, default);
        Assert.AreEqual(1L, page.TotalCount);
        Assert.AreEqual(kind, page.Items.Single().Kind);
        Assert.IsTrue(page.Items.Single().CanReview);
        Assert.AreEqual(season, page.Items.Single().SeasonNumber);
    }

    [TestMethod]
    public async Task RootOnlySecondPageRetainsIndependentChildProofsAndPolicyCursorBinding()
    {
        await using var fixture = new TestFixture();
        await TvBrowseFixture.SeedAsync(fixture, 3, 3, mirrors: true, unknown: false);
        var policy = new CleanupPolicy { IncludeNeverPlayed = true };
        var query = new SqliteTvDiscoveryQueries(fixture.DatabasePath);
        var request = new ListingRequest { PageSize = 1 };
        var first = await query.ReadAsync("grouped", request, policy, default);
        var second = await query.ReadAsync("grouped", request with { Cursor = first.NextCursor }, policy, default);
        Assert.AreEqual(3L, second.TotalCount);
        Assert.AreEqual(first.Revision, second.Revision);
        Assert.AreNotEqual(first.Items.Single().Key, second.Items.Single().Key);
        var proof = second.Items.Single().PreparedSelection!;
        Assert.IsTrue(proof.Complete);
        Assert.AreEqual(3, proof.EpisodeFingerprints.Count);
        foreach (var child in proof.EpisodeFingerprints)
        {
            var fresh = (await fixture.Cleanup.PreviewSelectionsAsync(policy, [child.Key], default)).Single();
            Assert.IsTrue(fresh.Eligible);
            Assert.AreEqual(fresh.Metrics.Item.Fingerprint, child.Value);
        }
        await Assert.ThrowsExceptionAsync<ReportingException>(() => query.ReadAsync("grouped",
            request with { Cursor = first.NextCursor }, policy with { LibraryIds = ["plex:tv"] }, default));
    }

    [TestMethod]
    public async Task NewProtectionAndHealthChangesInvalidateLaterRequestsWithoutCachedAdmission()
    {
        await using var fixture = new TestFixture();
        var seed = await TvBrowseFixture.SeedAsync(fixture, 1, 3, unknown: false);
        var policy = new CleanupPolicy { IncludeNeverPlayed = true };
        var query = new SqliteTvDiscoveryQueries(fixture.DatabasePath);
        var initial = (await query.ReadAsync("grouped", new(), policy, default)).Items.Single();
        Assert.IsTrue(initial.CanReview);
        await fixture.Store.WriteAsync(new Protection { Id = "new-protection", ItemKey = seed.Roots[0], Name = "New preservation" });
        Assert.AreEqual(0L, (await query.ReadAsync("grouped", new(), policy, default)).TotalCount);
        var shown = (await query.ReadAsync("grouped", new() { ShowBlocked = true }, policy, default)).Items.Single();
        Assert.IsFalse(shown.CanReview);
        Assert.IsTrue(shown.PreparedSelection!.Candidate.Reasons.Any(reason => reason.Contains("Protected", StringComparison.Ordinal)));
        var fresh = (await fixture.Cleanup.PreviewSelectionsAsync(policy, [initial.Key], default)).Single();
        Assert.IsFalse(fresh.Eligible);
        await fixture.Store.DeleteAsync<Protection>("new-protection");
        Assert.IsTrue((await query.ReadAsync("grouped", new(), policy, default)).Items.Single().CanReview);
        await fixture.Store.WriteAsync(fixture.Connection("plex") with { ServerIdentity = "synthetic-plex", LastSuccessfulSync = fixture.Now.AddDays(-2) });
        var unhealthy = (await query.ReadAsync("grouped", new() { ShowBlocked = true }, policy, default)).Items.Single();
        Assert.IsFalse(unhealthy.CanReview);
        Assert.AreEqual(0L, (await query.ReadAsync("grouped", new(), policy, default)).TotalCount);
        Assert.IsTrue(unhealthy.PreparedSelection!.Candidate.Reasons.Any(reason => reason.Contains("recent successful sync", StringComparison.Ordinal)));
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
    public async Task PartialEditionsAreFilteredBeforePagingWhileClosedSiblingsRemainSelectable()
    {
        await using var fixture = new TestFixture();
        var seed = await TvBrowseFixture.SeedAsync(fixture, 1, 2, mirrors: true, unknown: false);
        var copy = seed.Episodes.First(source => source.ConnectionId == "jf" && source.EpisodeNumber == 1);
        await fixture.Store.WriteAsync(copy with { Files = [.. copy.Files, new("/movies/show-0/extra.mkv", 1000)] });
        var policy = new CleanupPolicy { IncludeNeverPlayed = true };
        var query = new SqliteTvDiscoveryQueries(fixture.DatabasePath);
        Assert.AreEqual(0L, (await query.ReadAsync("grouped", new(), policy, default)).TotalCount);
        var page = await query.ReadAsync("episodes", new() { PageSize = 1 }, policy, default);
        Assert.AreEqual(1L, page.TotalCount);
        Assert.AreEqual(2, page.Items.Single().EpisodeNumber);
        Assert.IsTrue(page.Items.Single().CanReview);
        Assert.IsFalse(page.HasMore);
        var shown = await query.ReadAsync("episodes", new() { ShowBlocked = true }, policy, default);
        var blocked = shown.Items.Single(hit => hit.EpisodeNumber == 1);
        Assert.IsFalse(blocked.CanReview);
        Assert.IsTrue(blocked.PreparedSelection!.Candidate.Reasons.Any(reason => reason.Contains("partially overlap", StringComparison.Ordinal)));
        var fresh = (await fixture.Cleanup.PreviewSelectionsAsync(policy, [page.Items.Single().Key], default)).Single();
        Assert.IsTrue(fresh.Eligible, string.Join("; ", fresh.Reasons));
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
