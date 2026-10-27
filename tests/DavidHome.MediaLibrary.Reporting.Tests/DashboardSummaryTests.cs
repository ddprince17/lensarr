using System.Security.Claims;
using System.Text.Json;
using DavidHome.MediaLibrary.Reporting.Controllers;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;
using DavidHome.MediaLibrary.Reporting.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class DashboardSummaryTests
{
    [TestMethod]
    public async Task SummaryReusesTheSnapshotAndStillChecksPendingRequestsAndUncertainOutcomes()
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
        var store = new FaultingReportingStore(fixture.Store)
        {
            ForbiddenReads = [typeof(SourceItem), typeof(UsageCounter), typeof(PlayEvent), typeof(Connection), typeof(ContentIdentity)]
        };
        var cleanup = new CleanupService(store, fixture.Catalog, fixture.Analytics, fixture.Sync, fixture.Gate, new(false), NullLogger<CleanupService>.Instance, FakeExceptionDiagnostics.Instance);
        var summary = await cleanup.SummarizeAsync(snapshot, new(), fixture.Now, default);
        var preview = (await fixture.Cleanup.PreviewAsync(new())).Where(candidate => candidate.Eligible).ToArray();

        Assert.AreEqual(1, summary.EligibleTitles);
        Assert.AreEqual(preview.Length, summary.EligibleTitles);
        Assert.AreEqual(preview.Sum(candidate => candidate.Metrics.Item.EstimatedBytes ?? 0), summary.EstimatedBytes);
    }

    [DataTestMethod]
    [DataRow("admin", true)]
    [DataRow("viewer", false)]
    public async Task DashboardReturnsOnlyAnAdministratorSummaryAndDoesNotReadCleanupDataForViewers(string role, bool allowed)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex") with { Name = "Private server label", SecretCiphertext = "private-provider-token" });
        await fixture.SeedAsync(fixture.Movie("plex"));
        var store = new FaultingReportingStore(fixture.Store)
        {
            ForbiddenReads = allowed ? [] : [typeof(KeepRequest), typeof(CleanupBatch)]
        };
        var cleanup = new CleanupService(store, fixture.Catalog, fixture.Analytics, fixture.Sync, fixture.Gate, new(false), NullLogger<CleanupService>.Instance, FakeExceptionDiagnostics.Instance);
        var accounts = new AccountService(fixture.Store, new PasswordHasher<LocalAccount>(), fixture.AccountGate);
        var controller = new DashboardController(fixture.Store, accounts, fixture.Catalog, fixture.Analytics, cleanup)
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
        Assert.AreEqual(allowed ? JsonValueKind.Object : JsonValueKind.Null, json.GetProperty("cleanupSummary").ValueKind);
        if (allowed)
        {
            Assert.AreEqual(0, json.GetProperty("cleanupSummary").GetProperty("eligibleTitles").GetInt32());
        }
    }
}
