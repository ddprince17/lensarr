using System.Text.Json;
using DavidHome.Lensarr.AI.OpenAI;
using DavidHome.Lensarr.Api;
using DavidHome.Lensarr.Controllers;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class PreservationTitleTests
{
    [TestMethod]
    public async Task SearchAndResolveCoverTheWholeCatalogAndDistinguishMovieAndSeries()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        await fixture.SeedAsync([
            .. Enumerable.Range(1, 130).Select(index => fixture.Movie("plex", index.ToString(), index.ToString()) with
            {
                Title = "Catalog " + index.ToString("D3"),
                Year = 2000 + index,
                Files = [new($"/movies/{index}/movie.mkv", 1000)]
            }),
            fixture.Movie("plex", "series", "series") with { Title = "A TV series", Kind = MediaKind.Series }
        ]);
        var metadataStore = new FaultingReportingStore(fixture.Store)
        {
            ForbiddenReads = [typeof(PlayEvent), typeof(UsageCounter), typeof(Person), typeof(ExternalUser), typeof(MediaRequest), typeof(Protection), typeof(ServerWatchTime)]
        };
        var controller = new PreservationTitlesController(new CatalogService(metadataStore), fixture.Store, new(false), new FakeTitleSelector(), fixture.Queries);
        string? cursor = null;
        var count = 0;
        do
        {
            var page = Json(((OkObjectResult)await controller.SearchAsync(new()
            {
                Cursor = cursor,
                PageSize = 25
            })).Value);
            count += page.GetProperty("items").GetArrayLength();
            cursor = page.GetProperty("nextCursor").GetString();
            Assert.IsFalse(page.TryGetProperty("total", out _));
        }
        while (cursor is not null);
        Assert.AreEqual(131, count);
        var found = Json(((OkObjectResult)await controller.SearchAsync(new()
        {
            Search = "Catalog 130 2130 movie"
        })).Value);
        Assert.AreEqual(1, found.GetProperty("items").GetArrayLength());
        Assert.AreEqual("Catalog 130", found.GetProperty("items")[0].GetProperty("title").GetString());
        var series = Json(((OkObjectResult)await controller.SearchAsync(new()
        {
            Search = "series"
        })).Value);
        Assert.AreEqual(1, series.GetProperty("items").GetArrayLength());
        var key = found.GetProperty("items")[0].GetProperty("key").GetString()!;
        var resolved = Json(((OkObjectResult)await controller.ResolveAsync(new([key]), default)).Value);
        Assert.AreEqual("Catalog 130", resolved[0].GetProperty("title").GetString());
        Assert.IsTrue(resolved[0].GetProperty("available").GetBoolean());
        await Assert.ThrowsExceptionAsync<ReportingException>(() => controller.SearchAsync(new() { Search = new string('x', 301) }));
    }

    [TestMethod]
    public async Task OneExplicitRuleProtectsSeveralTitlesAndRemovingOneSelectionReleasesOnlyThatTitle()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        await fixture.SeedAsync([
            .. Enumerable.Range(1, 3).Select(index => fixture.Movie("plex", index.ToString(), index.ToString()) with
            {
                Files = [new($"/movies/{index}/movie.mkv", 1000)]
            })
        ]);
        using var http = new HttpClient(new ResponseHandler(_ => throw new InvalidOperationException("No AI call expected")));
        var controller = Rules(fixture, http);
        var titles = (await fixture.Catalog.ReadAsync()).Titles;
        await controller.SaveProtectionAsync("group", new("Selected favourites", null, null, null, null)
        {
            ItemKeys = [titles[0].Key, titles[1].Key, titles[0].Key]
        }, default);
        var saved = (await fixture.Store.ReadAsync<Protection>("group"))!;
        Assert.IsNull(saved.ItemKey);
        Assert.AreEqual(2, saved.ItemKeys.Length);
        var preview = await fixture.Cleanup.PreviewAsync(new()
        {
            IncludeNeverPlayed = true
        }, default);
        Assert.AreEqual(2, preview.Count(candidate => candidate.Reasons.Any(reason => reason.Contains("Selected favourites"))));
        Assert.IsTrue(preview.Single(candidate => candidate.Metrics.Item.Key == titles[2].Key).Eligible);
        await controller.SaveProtectionAsync("group", new("Selected favourites", null, null, null, null)
        {
            ItemKeys = [titles[1].Key]
        }, default);
        preview = await fixture.Cleanup.PreviewAsync(new()
        {
            IncludeNeverPlayed = true
        }, default);
        Assert.IsTrue(preview.Single(candidate => candidate.Metrics.Item.Key == titles[0].Key).Eligible);
        Assert.IsFalse(preview.Single(candidate => candidate.Metrics.Item.Key == titles[1].Key).Eligible);
        await controller.DeleteAsync("group", default);
        Assert.IsTrue((await fixture.Cleanup.PreviewAsync(new()
        {
            IncludeNeverPlayed = true
        }, default)).All(candidate => candidate.Eligible));
    }

    [TestMethod]
    public async Task LegacyKeysAndRetainedAliasesContinueToProtectCanonicalTitles()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        await fixture.SeedAsync(fixture.Movie("plex"));
        var identity = (await fixture.Store.ReadAllAsync<ContentIdentity>()).Single();
        identity.Aliases = ["old-title-key"];
        await fixture.Store.WriteAsync(identity);
        var snapshot = await fixture.Catalog.ReadAsync();
        var title = snapshot.Titles.Single();
        var legacy = JsonSerializer.Deserialize<Protection>("""{"id":"old","name":"Old exception","itemKey":"old-title-key"}""", ModelJson.Options)!;
        CollectionAssert.AreEqual(new[] { "Old exception" }, ProtectionService.Reasons(title, [legacy], fixture.Now));
        CollectionAssert.AreEqual(new[] { "Grouped" }, ProtectionService.Reasons(title, [new() { Name = "Grouped", ItemKeys = ["old-title-key"] }], fixture.Now));
        Assert.AreEqual(title.Key, PreservationTitles.Resolve(snapshot, ["old-title-key", title.Key]).Single().Key);
        using var http = new HttpClient(new ResponseHandler(_ => "{}"));
        await Rules(fixture, http).SaveProtectionAsync("new", new("Normalized", null, null, null, null)
        {
            ItemKeys = ["old-title-key", title.Key]
        }, default);
        CollectionAssert.AreEqual(new[] { title.Key }, (await fixture.Store.ReadAsync<Protection>("new"))!.ItemKeys);
        Assert.AreEqual(0, ProtectionService.Reasons(title, [legacy with { ExpiresAt = fixture.Now.AddDays(-1) }], fixture.Now).Length);
    }

    [TestMethod]
    public async Task ExistingUnavailableSelectionsRemainEditableWhileUnknownAdditionsAreRejectedAtomically()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        var movie = fixture.Movie("plex");
        await fixture.SeedAsync(movie);
        var key = (await fixture.Catalog.ReadAsync()).Titles.Single().Key;
        await fixture.Store.WriteAsync(new Protection { Id = "saved", Name = "Keep", ItemKey = key });
        await fixture.Store.WriteAsync(movie with
        {
            Available = false
        });
        var resolved = PreservationTitles.Resolve(await fixture.Catalog.ReadAsync(), [key]).Single();
        Assert.IsFalse(resolved.Available);
        Assert.AreEqual(movie.Title, resolved.Title);
        using var http = new HttpClient(new ResponseHandler(_ => "{}"));
        var controller = Rules(fixture, http);
        await controller.SaveProtectionAsync("saved", new("Keep renamed", null, null, null, null)
        {
            ItemKeys = [key]
        }, default);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => controller.SaveProtectionAsync("saved", new("Bad update", null, null, null, null) { ItemKeys = [key, "invented-key"] }, default));
        var saved = (await fixture.Store.ReadAsync<Protection>("saved"))!;
        Assert.AreEqual("Keep renamed", saved.Name);
        CollectionAssert.AreEqual(new[] { key }, saved.ItemKeys);
    }

    [DataTestMethod]
    [DataRow("empty")]
    [DataRow("mixed")]
    [DataRow("unknown")]
    [DataRow("blank")]
    [DataRow("too-many")]
    public async Task InvalidExplicitSelectionsCannotBeSaved(string scenario)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        await fixture.SeedAsync(fixture.Movie("plex"));
        var key = (await fixture.Catalog.ReadAsync()).Titles.Single().Key;
        using var http = new HttpClient(new ResponseHandler(_ => "{}"));
        var input = new ProtectionInput("Invalid", null, scenario == "mixed" ? new()
        {
            Genres = ["Drama"]
        } : null, null, null)
        {
            ItemKeys = scenario switch { "empty" => [], "mixed" => [key], "unknown" => ["invented-key"], "blank" => [" "], _ => [.. Enumerable.Repeat(key, 5001)] }
        };
        await Assert.ThrowsExceptionAsync<ReportingException>(() => Rules(fixture, http).SaveProtectionAsync("invalid", input, default));
        Assert.IsNull(await fixture.Store.ReadAsync<Protection>("invalid"));
    }

    [TestMethod]
    public async Task AiControllerUsesAllAvailableLogicalTitlesAndDoesNotSaveSuggestions()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        await fixture.SeedAsync([.. Enumerable.Range(1, 135).Select(index => fixture.Movie("plex", index.ToString(), index.ToString()))]);
        var title = (await fixture.Catalog.ReadAsync()).Titles.Last();
        var selector = new FakeTitleSelector { Draft = new([new(title.Key, "Imported family metadata")], "Review these titles", []) };
        var controller = new PreservationTitlesController(fixture.Catalog, fixture.Store, new(false), selector, fixture.Queries);
        var result = Json(((OkObjectResult)await controller.SuggestAsync(new("Preserve family films"), default)).Value);
        Assert.AreEqual(135, selector.Candidates.Count);
        Assert.AreEqual(135, result.GetProperty("catalogCount").GetInt32());
        Assert.AreEqual(title.Key, result.GetProperty("items")[0].GetProperty("title").GetProperty("key").GetString());
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<Protection>()).Length);
        var payload = JsonSerializer.Serialize(selector.Candidates, ModelJson.Options);
        Assert.IsFalse(payload.Contains("/movies/"));
        Assert.IsFalse(payload.Contains("secret", StringComparison.OrdinalIgnoreCase));
        selector.Draft = new([new("invented-key", "Wrong")], "Bad", []);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => controller.SuggestAsync(new("Preserve family films"), default));
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<Protection>()).Length);
    }

    [TestMethod]
    public async Task DemoAndInvalidPromptsCannotCallTheAiSelector()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var selector = new FakeTitleSelector();
        var controller = new PreservationTitlesController(fixture.Catalog, fixture.Store, new(true), selector, fixture.Queries);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => controller.SuggestAsync(new("Preserve family films"), default));
        controller = new PreservationTitlesController(fixture.Catalog, fixture.Store, new(false), selector, fixture.Queries);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => controller.SuggestAsync(new("a"), default));
        Assert.AreEqual(0, selector.Calls);
    }

    [TestMethod]
    public async Task ExplicitGroupedProtectionAddedAfterFinalReviewStillPreventsDeletion()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        var movie = fixture.Movie("plex");
        await fixture.SeedAsync(movie);
        fixture.Plex.Snapshot = new()
        {
            CatalogComplete = true,
            Items = [movie]
        };
        fixture.Plex.Verified = [movie];
        var key = (await fixture.Catalog.ReadAsync()).Titles.Single().Key;
        var batch = await fixture.Cleanup.CreateAsync("Reviewed", new()
        {
            IncludeNeverPlayed = true
        }, [key], "admin", default);
        await fixture.Workflow.StartNoticesAsync(batch.Id, "admin", default);
        await fixture.Workflow.ConfirmNoticesAsync(batch.Id, "admin", default);
        await fixture.PrepareExecutionAsync(batch.Id);
        await fixture.Store.WriteAsync(new Protection { Name = "Explicit title group", ItemKeys = [key] });
        await fixture.Cleanup.ExecuteAsync(batch.Id, "admin", default);
        Assert.AreEqual(0, fixture.Plex.Deletes);
        Assert.AreEqual(TargetStatus.Skipped, (await fixture.Store.ReadAsync<CleanupBatch>(batch.Id))!.Targets.Single().Status);
    }

    private static PreservationController Rules(TestFixture fixture, HttpClient http) => new(fixture.Gate, fixture.Store, new(false),
        fixture.Catalog, fixture.Cleanup, new OpenAiRuleInterpreter(http, new PlainSecrets()), fixture.Listings, fixture.Queries, new ProtectionRemovalService(fixture.Store, fixture.Gate, fixture.Clock))
    {
        ControllerContext = new()
        {
            HttpContext = new DefaultHttpContext()
        }
    };
    private static JsonElement Json(object? value) => JsonSerializer.SerializeToElement(value, ModelJson.Options);
}
