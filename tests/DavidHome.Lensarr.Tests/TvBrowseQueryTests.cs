using System.Security.Claims;
using System.Text.Json;
using DavidHome.Lensarr.Controllers;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class TvBrowseQueryTests
{
    [TestMethod]
    public async Task FlatPagesPassTwoHundredRowsAndKeepSpecialsUnknownSearchCountsAndScopeIdentity()
    {
        await using var fixture = new TestFixture();
        var seed = await TvBrowseFixture.SeedAsync(fixture, 4, 90);
        var queries = new SqliteTvBrowseQueries(fixture.DatabasePath);
        var seen = new HashSet<string>();
        string? cursor = null;
        do
        {
            var page = await queries.ReadAsync("episodes", null, new() { PageSize = 48, Cursor = cursor }, null, default);
            Assert.AreEqual(361L, page.TotalCount);
            Assert.IsTrue(page.Items.Length <= 48);
            foreach (var item in page.Items)
            {
                Assert.IsTrue(seen.Add(item.Key));
                Assert.IsTrue(seed.Roots.Contains(item.Root.Item.Key));
            }
            cursor = page.NextCursor;
        }
        while (cursor is not null);
        Assert.AreEqual(361, seen.Count);
        var special = await queries.ReadAsync("seasons", "0", new() { TitleKey = seed.Roots[0] }, null, default);
        Assert.AreEqual(0, special.Items.Single().Metrics.Item.SeasonNumber);
        Assert.AreEqual(30, special.Items[0].EpisodeCount);
        var unknown = await queries.ReadAsync("episodes", "unknown", new() { TitleKey = seed.Roots[0] }, null, default);
        Assert.IsNull(unknown.Items.Single().Metrics.Item.SeasonNumber);
        Assert.IsFalse(unknown.Items[0].CanReview);
        Assert.AreEqual("numbering-unavailable", unknown.Items[0].CanReviewReason);
        var search = await queries.ReadAsync("episodes", null, new() { Search = "Episode 0031", PageSize = 1 }, null, default);
        Assert.AreEqual(4L, search.TotalCount);
        Assert.AreEqual(2, search.Items.Single().Metrics.Item.EpisodeNumber);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => queries.ReadAsync("seasons", null,
            new() { Search = "Episode 0031", PageSize = 1, Cursor = search.NextCursor }, null, default));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => queries.ReadAsync("episodes", "1",
            new() { Search = "Episode 0031", PageSize = 1, Cursor = search.NextCursor }, null, default));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => queries.ReadAsync("episodes", null,
            new() { Search = "Episode 0031", PageSize = 1, Cursor = search.NextCursor, Sort = "recent" }, null, default));
    }

    [DataTestMethod]
    [DataRow(null)]
    [DataRow(1)]
    [DataRow(30)]
    public async Task LightweightFactsMatchGroupedMetricsAndHistoryPrecedence(int? days)
    {
        await using var fixture = new TestFixture();
        var seed = await TvBrowseFixture.SeedAsync(fixture, 2, 12, mirrors: true);
        var source = seed.Episodes.First(e => e.ConnectionId == "plex" && e.EpisodeNumber == 1);
        await fixture.Store.WriteAsync(new Person { Id = "viewer", Name = "Viewer" });
        await fixture.Store.WriteAsync(new ExternalUser { Id = "account", ConnectionId = "plex", ExternalId = "1", PersonId = "viewer" });
        await fixture.Store.WriteAsync(new UsageCounter { Id = "counter", ConnectionId = "plex", ExternalItemId = source.ExternalId, PlayCount = 7, LastPlayedAt = fixture.Now.AddDays(-2) });
        await fixture.Store.WriteManyAsync([
            new PlayEvent { Id = "native", ExternalEventId = "native", ConnectionId = "plex", MediaServerConnectionId = "plex", ExternalItemId = source.ExternalId,
                ExternalUserId = "1", StartedAt = fixture.Now.AddDays(-2), Evidence = EvidenceKind.NativeHistory },
            new PlayEvent { Id = "detailed", ExternalEventId = "detailed", ConnectionId = "plex", MediaServerConnectionId = "plex", ExternalItemId = source.ExternalId,
                ExternalUserId = "1", StartedAt = fixture.Now.AddDays(-2), ActiveSeconds = 3600, Evidence = EvidenceKind.DetailedSession }
        ]);
        var queries = new SqliteTvBrowseQueries(fixture.DatabasePath);
        var old = await new SqliteTvHierarchyQueries(fixture.DatabasePath).ReadAsync(seed.Roots[0], 0, true,
            new() { PageSize = 100, Days = days }, null, default);
        var page = await queries.ReadAsync("episodes", "0", new() { TitleKey = seed.Roots[0], PageSize = 100, Days = days }, null, default);
        Assert.AreEqual(old.Items.Length, page.Items.Length);
        foreach (var node in page.Items)
        {
            var expected = old.Items.Single(item => item.Key == node.Key).Candidate.Metrics;
            Assert.AreEqual(expected.RecordedPlays, node.Metrics.RecordedPlays);
            Assert.AreEqual(expected.ProviderPlayCount, node.Metrics.ProviderPlayCount);
            Assert.AreEqual(expected.WatchHours ?? -1, node.Metrics.WatchHours ?? -1, 0.0000001);
            Assert.AreEqual(expected.LastPlayedAt, node.Metrics.LastPlayedAt);
            Assert.AreEqual(expected.Item.EstimatedBytes, node.Metrics.Item.EstimatedBytes);
            Assert.AreEqual(2, node.SourceCount);
        }
        var filtered = await queries.ReadAsync("episodes", "0", new() { TitleKey = seed.Roots[0], PageSize = 100 },
            new() { LibraryIds = ["plex:tv"] }, default);
        Assert.IsTrue(filtered.Items.All(item => item.SourceCount == 1));
    }

    [TestMethod]
    public async Task CertificationIsExplicitRevisionCheckedAndBoundedSeparatelyFromBrowsing()
    {
        await using var fixture = new TestFixture();
        var seed = await TvBrowseFixture.SeedAsync(fixture, 1, 240, unknown: false);
        var queries = new SqliteTvBrowseQueries(fixture.DatabasePath);
        var page = await queries.ReadAsync("seasons", null, new() { TitleKey = seed.Roots[0], PageSize = 1 }, null, default);
        var node = page.Items[0];
        Assert.IsTrue(node.CanReview);
        Assert.AreEqual(0, node.Metrics.Item.Leaves.Length);
        Assert.AreEqual("", node.Metrics.Item.Fingerprint);
        var review = await queries.ReviewAsync(seed.Roots[0], node.Key, page.Revision, new() { IncludeNeverPlayed = true }, default);
        Assert.AreEqual(30, review.Node.EpisodeKeys.Length);
        Assert.AreEqual(30, review.Node.SourceItemIds.Length);
        Assert.IsTrue(review.Node.Complete);
        Assert.IsTrue(review.Node.Candidate.Eligible);
        var before = page.Revision;
        await fixture.Store.WriteAsync(seed.Episodes[0]);
        Assert.AreEqual(before, (await queries.ReadAsync("seasons", null, new() { TitleKey = seed.Roots[0] }, null, default)).Revision);
        await fixture.Store.WriteAsync(seed.Episodes[0] with { Files = [new("/movies/changed.mkv", 1000)] });
        var stale = await Assert.ThrowsExceptionAsync<ReportingException>(() => queries.ReviewAsync(seed.Roots[0], node.Key, before, new(), default));
        Assert.AreEqual(409, stale.StatusCode);
        var staleCursor = await Assert.ThrowsExceptionAsync<ReportingException>(() => queries.ReadAsync("seasons", null,
            new() { TitleKey = seed.Roots[0], PageSize = 1, Cursor = page.NextCursor }, null, default));
        Assert.AreEqual(409, staleCursor.StatusCode);
        await fixture.Store.WriteManyAsync(seed.Episodes.Select(e => e with { SeasonNumber = 1, EpisodeNumber = Array.IndexOf(seed.Episodes, e) + 1 }));
        var large = await queries.ReadAsync("seasons", "1", new() { TitleKey = seed.Roots[0] }, null, default);
        Assert.AreEqual(240, large.Items.Single().EpisodeCount);
        Assert.IsTrue(large.Items[0].CanReview);
        Assert.IsNull(large.Items[0].CanReviewReason);
        var complete = await queries.ReviewAsync(seed.Roots[0], large.Items[0].Key, large.Revision, new() { IncludeNeverPlayed = true }, default);
        Assert.IsTrue(complete.Node.Complete);
        Assert.AreEqual(240, complete.Node.EpisodeKeys.Length);
        var episodes = await queries.ReadAsync("episodes", "1", new() { TitleKey = seed.Roots[0] }, null, default);
        Assert.AreEqual(240L, episodes.TotalCount);
        Assert.IsTrue(episodes.HasMore);
        await fixture.Store.InitializeAsync();
        var reopened = await queries.ReadAsync("episodes", "1", new() { TitleKey = seed.Roots[0] }, null, default);
        Assert.AreEqual(episodes.TotalCount, reopened.TotalCount);
        Assert.AreEqual(episodes.Revision, reopened.Revision);
    }

    [DataTestMethod]
    [DataRow("admin")]
    [DataRow("viewer")]
    public async Task BrowseHttpShapeNeverContainsSelectionProofOrEagerFileInventories(string role)
    {
        await using var fixture = new TestFixture();
        await TvBrowseFixture.SeedAsync(fixture, 1, 12);
        var controller = new TvBrowseController(new SqliteTvBrowseQueries(fixture.DatabasePath), fixture.CurrentPerson)
        {
            ControllerContext = new() { HttpContext = new DefaultHttpContext { User = new(new ClaimsIdentity([new Claim(ClaimTypes.Role, role)], "test")) } }
        };
        var result = (OkObjectResult)await controller.BrowseAsync(new(), "episodes");
        var json = JsonSerializer.SerializeToElement(result.Value, ModelJson.Options);
        var node = json.GetProperty("items")[0];
        Assert.IsTrue(node.GetProperty("reviewRequired").GetBoolean());
        Assert.AreEqual(JsonValueKind.Null, node.GetProperty("eligible").ValueKind);
        Assert.AreEqual(0, node.GetProperty("item").GetProperty("sources").GetArrayLength());
        var sources = node.GetProperty("rootItem").GetProperty("sources").EnumerateArray().ToArray();
        Assert.AreEqual(role == "admin" ? 1 : 0, sources.Length);
        Assert.IsTrue(sources.All(source => source.GetProperty("files").GetArrayLength() == 0));
        foreach (var field in new[] { "fingerprint", "episodeFingerprints", "episodeAssets", "assetKeys", "episodeKeys", "sourceItemIds" })
        {
            Assert.IsFalse(node.TryGetProperty(field, out _));
        }
        Assert.AreEqual("series-0000", node.GetProperty("rootKey").GetString());
    }
}
