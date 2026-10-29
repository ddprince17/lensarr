using System.Security.Claims;
using System.Text.Json;
using DavidHome.Lensarr.Controllers;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class DashboardSummaryTests
{
    [TestMethod]
    public async Task IndexedSummaryStillChecksPendingRequestsAndUncertainOutcomes()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        var movies = Enumerable.Range(1, 3).Select(index => fixture.Movie("plex", index.ToString(), index.ToString()) with
        {
            Files = [new($"/movies/{index}/movie.mkv", 1000)]
        }).ToArray();
        await fixture.SeedAsync(movies);
        await fixture.Store.WriteManyAsync(movies.Select(movie => new UsageCounter
        {
            Id = movie.Id,
            ConnectionId = "plex",
            ExternalItemId = movie.ExternalId,
            PlayCount = 1,
            LastPlayedAt = fixture.Now.AddYears(-2)
        }));
        var snapshot = await fixture.Catalog.ReadAsync();
        Assert.AreEqual(3, fixture.Cleanup.Evaluate(snapshot, new(), new(), [], fixture.Now).Count(candidate => candidate.Eligible));
        await fixture.Store.WriteAsync(new KeepRequest { ItemKey = snapshot.Titles[0].Key });
        await fixture.Store.WriteAsync(new CleanupBatch
        {
            Status = BatchStatus.Completed,
            Targets = [new() { ItemKey = snapshot.Titles[1].Key, Status = TargetStatus.Uncertain }]
        });
        var summary = (await fixture.Queries.DashboardAsync(null, null, true)).CleanupSummary!;
        var preview = (await fixture.Cleanup.PreviewAsync(new())).Where(candidate => candidate.Eligible).ToArray();

        Assert.AreEqual(1, summary.EligibleTitles);
        Assert.AreEqual(preview.Length, summary.EligibleTitles);
        Assert.AreEqual(preview.Sum(candidate => candidate.Metrics.Item.EstimatedBytes ?? 0), summary.EstimatedBytes);
    }

    [TestMethod]
    public async Task IndexedSummaryRetainsAliasProtectionExpiryResumeFileAgeAndServerHealthChecks()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        var movies = Enumerable.Range(0, 8).Select(i => fixture.Movie("plex", i.ToString(), i.ToString()) with
        {
            Files = [new($"/movies/{i}/movie.mkv", 1000)]
        }).ToArray();
        await fixture.SeedAsync(movies);
        await fixture.Store.WriteManyAsync(movies.Select(movie => new UsageCounter
        {
            Id = movie.Id,
            ConnectionId = "plex",
            ExternalItemId = movie.ExternalId,
            PlayCount = 1,
            LastPlayedAt = fixture.Now.AddYears(-2)
        }));
        var snapshot = await fixture.Catalog.ReadAsync();
        var identities = movies.Select(movie => snapshot.Identities.Single(identity => identity.SourceItemIds.Contains(movie.Id))).ToArray();
        await fixture.Store.WriteManyAsync(identities.Take(4).Select((identity, i) => identity with { Aliases = ["old-" + i] }));
        await fixture.Store.WriteManyAsync([
            new Protection { ItemKey = "old-0", Name = "Retain alias" },
            new Protection { ItemKey = "old-1", Name = "Expired", ExpiresAt = fixture.Now.AddMinutes(-1) }
        ]);
        await fixture.Store.WriteAsync(new KeepRequest { ItemKey = "old-2" });
        await fixture.Store.WriteAsync(new CleanupBatch { Targets = [new() { ItemKey = "old-3", Status = TargetStatus.Uncertain }] });
        await fixture.Store.WriteAsync(new UsageCounter
        {
            Id = movies[4].Id,
            ConnectionId = "plex",
            ExternalItemId = movies[4].ExternalId,
            PlayCount = 1,
            LastPlayedAt = fixture.Now.AddYears(-2),
            HasResumePosition = true
        });
        await fixture.SeedAsync(movies[5] with { SourceAddedAt = fixture.Now }, movies[6] with { Files = movies[7].Files });

        var summary = (await fixture.Queries.DashboardAsync(null, null, true)).CleanupSummary!;
        var preview = (await fixture.Cleanup.PreviewAsync(new())).Where(candidate => candidate.Eligible).ToArray();
        Assert.AreEqual(1, summary.EligibleTitles);
        Assert.AreEqual(preview.Length, summary.EligibleTitles);
        Assert.AreEqual(preview.Sum(candidate => candidate.Metrics.Item.EstimatedBytes ?? 0), summary.EstimatedBytes);
        await fixture.Store.WriteAsync(fixture.Connection("plex") with { Error = "Needs attention" });
        Assert.AreEqual(0, (await fixture.Queries.DashboardAsync(null, null, true)).CleanupSummary!.EligibleTitles);
        await fixture.Store.WriteAsync(fixture.Connection("plex") with { DeletionEnabled = false });
        Assert.AreEqual(0, (await fixture.Queries.DashboardAsync(null, null, true)).CleanupSummary!.EligibleTitles);
    }

    [DataTestMethod]
    [DataRow("admin", true)]
    [DataRow("viewer", false)]
    public async Task DashboardReturnsOnlyEntitledAdministratorDetails(string role, bool allowed)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex") with { Name = "Private server label", SecretCiphertext = "private-provider-token" });
        await fixture.SeedAsync(fixture.Movie("plex"));
        var accounts = fixture.CurrentPerson;
        var controller = new DashboardController(fixture.Queries, accounts)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, role)], "test")) } }
        };

        var response = (OkObjectResult)await controller.DashboardAsync(30, default);
        var json = JsonSerializer.SerializeToElement(response.Value, ModelJson.Options);
        var source = json.GetProperty("sources").EnumerateArray().Single();
        Assert.AreEqual(allowed ? "Private server label" : "Plex", source.GetProperty("name").GetString());
        Assert.AreEqual("plex", source.GetProperty("provider").GetString());
        Assert.IsFalse(source.TryGetProperty("secretCiphertext", out _));
        Assert.IsFalse(source.TryGetProperty("baseUrl", out _));
        var titleSources = json.GetProperty("topTitles")[0].GetProperty("sources").EnumerateArray().ToArray();
        Assert.AreEqual(allowed ? 1 : 0, titleSources.Length);
        if (allowed)
        {
            Assert.AreEqual(1, titleSources[0].GetProperty("files").GetArrayLength());
        }
        Assert.AreEqual(allowed ? JsonValueKind.Object : JsonValueKind.Null, json.GetProperty("cleanupSummary").ValueKind);
        if (allowed)
        {
            Assert.AreEqual(0, json.GetProperty("cleanupSummary").GetProperty("eligibleTitles").GetInt32());
        }
    }
}
