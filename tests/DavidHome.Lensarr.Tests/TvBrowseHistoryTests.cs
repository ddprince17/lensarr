using System.Security.Claims;
using DavidHome.Lensarr.Controllers;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.AspNetCore.Http;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class TvBrowseHistoryTests
{
    [TestMethod]
    public async Task SourceChoicesAndHistoryArePagedWithoutCertificationAndRetainUnknownSourceIdentity()
    {
        await using var fixture = new TestFixture();
        var seed = await TvBrowseFixture.SeedAsync(fixture, 2, 240);
        var source = seed.Episodes.Single(e => e.SeasonNumber is null);
        await fixture.Store.WriteManyAsync([
            new Person { Id = "viewer", Name = "Viewer" },
            new Person { Id = "other", Name = "Other" }
        ]);
        await fixture.Store.WriteManyAsync([
            new ExternalUser { Id = "viewer-account", ConnectionId = "plex", ExternalId = "1", PersonId = "viewer" },
            new ExternalUser { Id = "other-account", ConnectionId = "plex", ExternalId = "2", PersonId = "other" }
        ]);
        await fixture.Store.WriteManyAsync(Enumerable.Range(0, 5).Select(i => new PlayEvent
        {
            Id = "unknown-play-" + i,
            ExternalEventId = "unknown-play-" + i,
            ConnectionId = "plex",
            MediaServerConnectionId = "plex",
            ExternalItemId = source.ExternalId,
            ExternalUserId = i == 4 ? "2" : "1",
            StartedAt = fixture.Now.AddHours(-i),
            ProgressPercent = i * 20,
            Evidence = EvidenceKind.NativeHistory
        }));
        var query = new SqliteTvBrowseQueries(fixture.DatabasePath);
        var unknown = (await query.ReadAsync("episodes", "unknown", new() { TitleKey = seed.Roots[0] }, null, default)).Items.Single();
        Assert.IsFalse(unknown.CanReview);
        var choices = await query.SourcesAsync(seed.Roots[0], unknown.Key, new() { PageSize = 1 }, default);
        Assert.AreEqual(source.Id, choices.Items.Single().SourceItemId);
        Assert.IsNull(choices.Items[0].SeasonNumber);
        var history = await query.ActivityAsync(seed.Roots[0], unknown.Key, "viewer", new() { PageSize = 2, SourceItemId = source.Id }, default);
        Assert.AreEqual(2, history.Items.Length);
        Assert.IsTrue(history.HasMore);
        Assert.IsTrue(history.Items.All(play => play.TitleKey == seed.Roots[0] && play.SourceItemId == source.Id && play.MediaServerConnectionId == "plex"));
        Assert.IsTrue(history.Items.All(play => play.SeasonNumber is null && play.EpisodeNumber is null));
        var next = await query.ActivityAsync(seed.Roots[0], unknown.Key, "viewer",
            new() { PageSize = 2, SourceItemId = source.Id, Cursor = history.NextCursor }, default);
        Assert.AreEqual(2, next.Items.Length);
        Assert.IsFalse(next.HasMore);
        Assert.IsFalse(next.Items.Any(play => play.Id == "unknown-play-4"));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => query.ActivityAsync(seed.Roots[0], unknown.Key, "other",
            new() { PageSize = 2, SourceItemId = source.Id, Cursor = history.NextCursor }, default));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => query.ActivityAsync(seed.Roots[1], unknown.Key, "viewer", new(), default));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => query.SourcesAsync(seed.Roots[0], unknown.Key,
            new() { SourceItemId = seed.Episodes.First(e => e.SeriesExternalId == "show-1").Id }, default));
    }

    [TestMethod]
    public async Task HistoryCopyPagesCanExceedTwoHundredWhileSelectionStillCannot()
    {
        await using var fixture = new TestFixture();
        var seed = await TvBrowseFixture.SeedAsync(fixture, 1, 240, unknown: false);
        await fixture.Store.WriteManyAsync(seed.Episodes.Select((e, index) => e with { SeasonNumber = 1, EpisodeNumber = index + 1 }));
        var query = new SqliteTvBrowseQueries(fixture.DatabasePath);
        var season = (await query.ReadAsync("seasons", "1", new() { TitleKey = seed.Roots[0] }, null, default)).Items.Single();
        Assert.IsFalse(season.CanReview);
        var ids = new HashSet<string>();
        string? cursor = null;
        do
        {
            var page = await query.SourcesAsync(seed.Roots[0], season.Key, new() { PageSize = 96, Cursor = cursor }, default);
            foreach (var source in page.Items)
            {
                Assert.IsTrue(ids.Add(source.SourceItemId));
            }
            cursor = page.NextCursor;
        }
        while (cursor is not null);
        Assert.AreEqual(240, ids.Count);
        var controller = new TvBrowseController(query, fixture.CurrentPerson)
        {
            ControllerContext = new() { HttpContext = new DefaultHttpContext { User = new(new ClaimsIdentity([new Claim(ClaimTypes.Role, "viewer")], "test")) } }
        };
        var denied = await Assert.ThrowsExceptionAsync<ReportingException>(() => controller.HistoryAsync(seed.Roots[0], season.Key, "another-person", new(), default));
        Assert.AreEqual(403, denied.StatusCode);
        Assert.AreEqual(0, fixture.Plex.Deletes);
        Assert.AreEqual(0, fixture.Sonarr.SelectiveUnmonitors);
    }
}
