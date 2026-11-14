using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class CleanupDiscoveryEligibilityTests
{
    [DataTestMethod]
    [DataRow("grouped")]
    [DataRow("seasons")]
    [DataRow("episodes")]
    public async Task KnownProtectionsAndKeepsAreFilteredBeforePagingAndCountsWhileReasonsRemainVisible(string view)
    {
        await using var fixture = new TestFixture();
        var seed = await TvBrowseFixture.SeedAsync(fixture, 4, 31, unknown: false);
        await fixture.Store.WriteAsync(new Protection { Id = "protected", Name = "Family", ItemKey = seed.Roots[0] });
        await fixture.Store.WriteAsync(new Protection { Id = "expired", Name = "Expired", ItemKey = seed.Roots[2], ExpiresAt = fixture.Now.AddDays(-1) });
        await fixture.Store.WriteAsync(new KeepRequest { Id = "keep", ItemKey = CleanupScopes.Key(seed.Roots[1], 0), Status = "pending" });
        var query = new SqliteTvDiscoveryQueries(fixture.DatabasePath);
        var policy = new CleanupPolicy { IncludeNeverPlayed = true };
        var request = new ListingRequest { PageSize = 1 };
        var found = new HashSet<string>();
        long? count = null;
        do
        {
            var page = await query.ReadAsync(view, request, policy, default);
            count ??= page.TotalCount;
            Assert.AreEqual(count.Value, page.TotalCount);
            Assert.IsTrue(page.Items.All(row => row.Eligibility.BlockingReasons.Length == 0));
            foreach (var row in page.Items)
            {
                Assert.IsTrue(found.Add(row.Key));
                Assert.AreNotEqual(seed.Roots[0], row.RootKey);
                if (row.RootKey == seed.Roots[1])
                {
                    Assert.AreEqual(1, row.SeasonNumber);
                }
            }
            request = request with { Cursor = page.NextCursor };
        }
        while (request.Cursor is not null);
        Assert.AreEqual(view == "grouped" ? 2L : view == "seasons" ? 5L : 63L, count);
        Assert.AreEqual(count.Value, (long)found.Count);
        var shown = await query.ReadAsync(view, new() { PageSize = 100, ShowBlocked = true }, policy, default);
        Assert.AreEqual(view == "grouped" ? 4L : view == "seasons" ? 8L : 124L, shown.TotalCount);
        Assert.IsTrue(shown.Items.Any(row => row.RootKey == seed.Roots[0] && row.Eligibility.BlockingReasons.Contains("Protected by an active preservation rule")));
        Assert.IsTrue(shown.Items.All(row => row.Eligibility.PolicyEligible == true), "Safeguards must not be mislabeled as policy failures.");
        var library = await query.ReadAsync(view, new() { TitleKey = seed.Roots[0] }, null, default);
        Assert.IsTrue(library.TotalCount > 0, "Cleanup blockers must not hide ordinary catalog browsing.");
        Assert.AreEqual(0, fixture.Plex.Deletes);
        Assert.AreEqual(0, fixture.Sonarr.SelectiveUnmonitors);
    }

    [TestMethod]
    public async Task ActiveRootProtectionAlsoHidesUnnumberedChildrenWithoutChangingTheirPolicyState()
    {
        await using var fixture = new TestFixture();
        var seed = await TvBrowseFixture.SeedAsync(fixture, 1, 2);
        await fixture.Store.WriteAsync(new Protection { Id = "root", Name = "Family", ItemKey = seed.Roots[0] });
        var query = new SqliteTvDiscoveryQueries(fixture.DatabasePath);
        var policy = new CleanupPolicy { IncludeNeverPlayed = true };
        Assert.AreEqual(0L, (await query.ReadAsync("episodes", new(), policy, default)).TotalCount);
        var shown = await query.ReadAsync("episodes", new() { ShowBlocked = true }, policy, default);
        var unknown = shown.Items.Single(row => row.SeasonNumber is null);
        Assert.AreEqual(1, unknown.Eligibility.BlockingReasons.Length);
        Assert.AreEqual(true, unknown.Eligibility.PolicyEligible);
        Assert.AreEqual("numbering-unavailable", unknown.CanReviewReason);
    }

    [TestMethod]
    public async Task ScopedProtectionDoesNotDisableSiblingsAndRefreshesWhenRuleOrCatalogChanges()
    {
        await using var fixture = new TestFixture();
        var seed = await TvBrowseFixture.SeedAsync(fixture, 1, 31, unknown: false);
        var query = new SqliteTvDiscoveryQueries(fixture.DatabasePath);
        var policy = new CleanupPolicy { IncludeNeverPlayed = true };
        var rule = new Protection { Id = "season", Name = "Season zero", ItemKey = CleanupScopes.Key(seed.Roots[0], 0) };
        await fixture.Store.WriteAsync(rule);
        var page = await query.ReadAsync("episodes", new(), policy, default);
        Assert.AreEqual(1L, page.TotalCount);
        Assert.AreEqual(1, page.Items.Single().SeasonNumber);
        var admission = (await fixture.Cleanup.PreviewSelectionsAsync(policy, [page.Items.Single().Key], default)).Single();
        Assert.IsTrue(admission.Eligible, string.Join("; ", admission.Reasons));
        await fixture.Store.WriteAsync(seed.Episodes.Last() with { Title = "Renamed sibling" });
        Assert.AreEqual(1L, (await query.ReadAsync("episodes", new(), policy, default)).TotalCount);
        await fixture.Store.WriteAsync(rule with { ExpiresAt = fixture.Now.AddMinutes(-1) });
        Assert.AreEqual(31L, (await query.ReadAsync("episodes", new(), policy, default)).TotalCount);
        await fixture.Store.WriteAsync(fixture.Connection("plex") with { DeletionEnabled = false });
        Assert.AreEqual(0L, (await query.ReadAsync("episodes", new(), policy, default)).TotalCount);
        var shown = await query.ReadAsync("episodes", new() { ShowBlocked = true }, policy, default);
        Assert.IsTrue(shown.Items.All(row => row.Eligibility.BlockingReasons.Contains("Deletion is disabled on a source media server")));
    }
}
