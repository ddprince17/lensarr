using System.Security.Claims;
using System.Text.Json;
using DavidHome.Lensarr.Api;
using DavidHome.Lensarr.Controllers;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class PeopleBrowsingTests
{
    [TestMethod]
    public async Task SearchFindsProfileAndLinkedAccountIdentitiesWithoutRequiringCounts()
    {
        await using var fixture = new TestFixture();
        await SeedAsync(fixture);
        var controller = Controller(fixture);
        foreach (var search in new[] { " viewer 27 ", "PROFILE27@EXAMPLE.TEST", "ACCOUNT27@EXAMPLE.TEST", "handle-user-27" })
        {
            var result = Json(await controller.BrowseAsync(new()
            {
                Search = search
            }, default));
            Assert.AreEqual(1, result.GetProperty("items").GetArrayLength());
            Assert.IsFalse(result.GetProperty("hasMore").GetBoolean());
            Assert.AreEqual("person-27", result.GetProperty("items")[0].GetProperty("id").GetString());
        }
        var missing = Json(await controller.BrowseAsync(new()
        {
            Search = "not-present"
        }, default));
        Assert.AreEqual(0, missing.GetProperty("items").GetArrayLength());
        Assert.IsFalse(missing.TryGetProperty("total", out _));
    }

    [TestMethod]
    public async Task CursorPagingUsesStableDirectoryOrderingWithoutAnExactCount()
    {
        await using var fixture = new TestFixture();
        await SeedAsync(fixture);
        var controller = Controller(fixture);
        string? cursor = null;
        var ids = new List<string>();
        do
        {
            var result = Json(await controller.BrowseAsync(new()
            {
                Sort = "name",
                Cursor = cursor,
                PageSize = 12
            }, default));
            Assert.IsFalse(result.TryGetProperty("total", out _));
            Assert.IsTrue(result.GetProperty("items").GetArrayLength() <= 12);
            ids.AddRange(result.GetProperty("items").EnumerateArray().Select(person => person.GetProperty("id").GetString()!));
            cursor = result.GetProperty("nextCursor").GetString();
        }
        while (cursor is not null);
        Assert.AreEqual(28, ids.Count);
        Assert.AreEqual(28, ids.Distinct().Count());
        var choices = Json(await controller.ChoicesAsync(new()
        {
            PageSize = 100
        }, default));
        var expected = choices.GetProperty("items").EnumerateArray().Select(person => person.GetProperty("id").GetString()).ToArray();
        CollectionAssert.AreEqual(expected, ids.ToArray());
    }

    [TestMethod]
    public async Task PlatformFiltersPeopleWhilePreservingCombinedHoursAndActivityFiltersUseTheSelectedPeriod()
    {
        await using var fixture = new TestFixture();
        await SeedAsync(fixture);
        var controller = Controller(fixture);
        var result = Json(await controller.BrowseAsync(new()
        {
            Search = "viewer 27",
            Platform = ProviderKind.Jellyfin,
            Days = 30
        }, default));
        Assert.AreEqual(2 + 300d / 3600, result.GetProperty("items")[0].GetProperty("watchHours").GetDouble(), 0.0000001);
        Assert.AreEqual(2, result.GetProperty("items")[0].GetProperty("accounts").GetArrayLength());
        var inactive = Json(await controller.BrowseAsync(new()
        {
            Activity = "inactive",
            Days = 1,
            PageSize = 100
        }, default));
        Assert.AreEqual(28, inactive.GetProperty("items").GetArrayLength());
        var active = Json(await controller.BrowseAsync(new()
        {
            Activity = "active",
            Days = 1
        }, default));
        Assert.AreEqual(0, active.GetProperty("items").GetArrayLength());
        var noPlatform = Json(await controller.BrowseAsync(new()
        {
            Platform = ProviderKind.Seerr
        }, default));
        Assert.AreEqual(0, noPlatform.GetProperty("items").GetArrayLength());
        CollectionAssert.AreEquivalent(new[] { "plex", "jellyfin" }, noPlatform.GetProperty("platforms").EnumerateArray().Select(value => value.GetString()).ToArray());
    }

    [TestMethod]
    public async Task ViewerFiltersCountsAndDetailsCannotRevealOtherPeopleOrPrivateConnectionNames()
    {
        await using var fixture = new TestFixture();
        await SeedAsync(fixture);
        await fixture.Authentication.CreateUserAsync("viewer", personId: "person-0");
        var controller = Controller(fixture, "viewer");
        var result = Json(await controller.BrowseAsync(new(), default));
        Assert.AreEqual(1, result.GetProperty("items").GetArrayLength());
        Assert.AreEqual("person-0", result.GetProperty("items")[0].GetProperty("id").GetString());
        var hidden = Json(await controller.BrowseAsync(new()
        {
            Search = "viewer 27"
        }, default));
        Assert.AreEqual(0, hidden.GetProperty("items").GetArrayLength());
        var own = Json(await controller.ActivityAsync("person-0", new()
        {
            Days = 30
        }));
        Assert.IsFalse(own.GetRawText().Contains("Private server", StringComparison.Ordinal));
        var forbidden = await Assert.ThrowsExceptionAsync<ReportingException>(() => controller.ActivityAsync("person-1", new()));
        Assert.AreEqual(404, forbidden.StatusCode);
        var missing = await Assert.ThrowsExceptionAsync<ReportingException>(() => Controller(fixture).ActivityAsync("missing", new()));
        Assert.AreEqual(404, missing.StatusCode);
    }

    [DataTestMethod]
    [DataRow("invalid", "all")]
    [DataRow("hours", "invalid")]
    public async Task UnknownBrowseControlsAreRejected(string sort, string activity)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await Assert.ThrowsExceptionAsync<ReportingException>(() => Controller(fixture).BrowseAsync(new() { Sort = sort, Activity = activity }, default));
    }

    private static async Task SeedAsync(TestFixture fixture)
    {
        await fixture.InitializeAsync();
        var snapshot = AnalyticsScalabilityFixture.Create(28, 28);
        await fixture.Store.WriteManyAsync(snapshot.Connections.Select(connection => connection with { Name = "Private server " + connection.Id }));
        await fixture.SeedAsync(snapshot.Sources);
        await fixture.Store.WriteManyAsync(snapshot.People.Select(person => person with { Email = "profile" + person.Id[7..] + "@example.test" }));
        await fixture.Store.WriteManyAsync(snapshot.Users.Select(account => account with { Name = "handle-" + account.ExternalId, Email = "account" + account.ExternalId[5..] + "@example.test" }));
        await fixture.Store.WriteManyAsync(snapshot.Events.Select(play => play with { StartedAt = fixture.Now.AddDays(-2), EndedAt = fixture.Now.AddDays(-2).AddMinutes(5) }));
        await fixture.Store.WriteManyAsync(snapshot.Counters.Select(counter => counter with { LastPlayedAt = counter.PlayCount > 0 ? fixture.Now.AddDays(-2) : null }));
    }

    private static PeopleController Controller(TestFixture fixture, string role = "admin") =>
        new(fixture.Gate, fixture.Store, fixture.CurrentPerson,
            fixture.Cleanup, fixture.Queries, fixture.Duplicates, new PersonPreferenceService(fixture.Store, fixture.Gate), new LibraryAccessService(fixture.Store, new DavidHome.Lensarr.Storage.Sqlite.SqliteLibraryAccessQueries(fixture.DatabasePath), fixture.Clock, new(false), fixture.Gate))
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim(ClaimTypes.Role, role), new Claim(ClaimTypes.NameIdentifier, "viewer")], "test"))
                }
            }
        };

    private static JsonElement Json(IActionResult response) => JsonSerializer.SerializeToElement(((OkObjectResult)response).Value, ModelJson.Options);
}
