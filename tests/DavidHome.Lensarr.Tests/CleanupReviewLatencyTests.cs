using System.Diagnostics;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
[DoNotParallelize]
public sealed class CleanupReviewLatencyTests
{
    public TestContext TestContext { get; set; } = null!;

    [DataTestMethod]
    [DataRow(1)]
    [DataRow(441)]
    public async Task RepresentativeFinalReviewProbesOnceWithoutImporting(int count)
    {
        await using var fixture = new TestFixture();
        var (keys, _) = await CleanupDraftFixture.SeedAsync(fixture);
        var catalog = await fixture.Catalog.ReadCatalogAsync();
        var movies = catalog.Titles.Where(title => title.Kind == MediaKind.Movie).Select(title => title.Key).ToHashSet();
        var selected = keys.OrderByDescending(movies.Contains).Take(count).ToArray();
        var probes = 0;
        fixture.Plex.Probe = (connection, _) =>
        {
            probes++;
            return Task.FromResult(new ProbeResult(connection.ServerIdentity!, "1", [], []));
        };
        fixture.Plex.ReadFailure = new InvalidOperationException("Review must not import the library.");
        var draft = await fixture.Cleanup.CreateAsync("Review timing", new CleanupPolicy { IncludeNeverPlayed = true }, selected, "admin", default);
        await fixture.Workflow.StartNoticesAsync(draft.Id, "admin", default, 0);
        await fixture.Workflow.ConfirmNoticesAsync(draft.Id, "admin", default);
        await fixture.Lifecycle.ProcessAsync(default);

        var watch = Stopwatch.StartNew();
        var review = await fixture.PrepareCleanupReviewAsync(draft.Id, default);
        watch.Stop();
        TestContext.WriteLine($"Reviewed {count} titles in {watch.Elapsed.TotalMilliseconds:F1} ms with {probes} server probes.");
        CollectionAssert.AreEquivalent(selected, review.Items.Select(item => item.ItemKey).ToArray());
        Assert.AreEqual(count, review.Items.Count(item => item.Eligible));
        Assert.AreEqual(1, probes);
        Assert.AreEqual(0, fixture.Plex.Deletes);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<SyncRun>()).Length);
    }
}
