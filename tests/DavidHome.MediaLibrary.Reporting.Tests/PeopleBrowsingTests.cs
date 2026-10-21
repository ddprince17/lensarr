using System.Security.Claims;
using System.Text.Json;
using DavidHome.MediaLibrary.Reporting.Api;
using DavidHome.MediaLibrary.Reporting.Controllers;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;
using DavidHome.MediaLibrary.Reporting.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class PeopleBrowsingTests
{
    [TestMethod]
    public async Task SearchFindsProfileAndLinkedAccountIdentitiesBeyondTheFirstPageAndClampsTheResultPage()
    {
        await using var fixture = new TestFixture();
        await SeedAsync(fixture);
        var controller = Controller(fixture);
        foreach (var search in new[] { " viewer 27 ", "PROFILE27@EXAMPLE.TEST", "ACCOUNT27@EXAMPLE.TEST", "handle-user-27" })
        {
            var result = Json(await controller.BrowseAsync(new() { Search = search, Page = 99 }, default));
            Assert.AreEqual(1, result.GetProperty("total").GetInt32());
            Assert.AreEqual(1, result.GetProperty("page").GetInt32());
            Assert.AreEqual("person-27", result.GetProperty("items")[0].GetProperty("id").GetString());
        }
        var missing = Json(await controller.BrowseAsync(new() { Search = "not-present", Page = int.MaxValue }, default));
        Assert.AreEqual(0, missing.GetProperty("total").GetInt32());
        Assert.AreEqual(28, missing.GetProperty("totalPeople").GetInt32());
        Assert.AreEqual(1, missing.GetProperty("page").GetInt32());
    }

    [TestMethod]
    public async Task PagingUsesAStableFullDirectorySortAndDoesNotChangeLegacyDirectoryResponses()
    {
        await using var fixture = new TestFixture();
        await SeedAsync(fixture);
        var controller = Controller(fixture);
        var ids = new List<string>();
        foreach (var page in new[] { 1, 2, 3 })
        {
            var result = Json(await controller.BrowseAsync(new() { Sort = "name", Page = page }, default));
            Assert.AreEqual(28, result.GetProperty("total").GetInt32());
            Assert.AreEqual(page == 3 ? 4 : 12, result.GetProperty("items").GetArrayLength());
            ids.AddRange(result.GetProperty("items").EnumerateArray().Select(person => person.GetProperty("id").GetString()!));
        }
        Assert.AreEqual(28, ids.Distinct().Count());
        var legacy = Json(await controller.PeopleAsync(null, default));
        Assert.AreEqual(JsonValueKind.Array, legacy.ValueKind);
        Assert.AreEqual(28, legacy.GetArrayLength());
        var expected = legacy.EnumerateArray().OrderBy(person => person.GetProperty("name").GetString(), StringComparer.OrdinalIgnoreCase)
            .Select(person => person.GetProperty("id").GetString()).ToArray();
        CollectionAssert.AreEqual(expected, ids.ToArray());
    }

    [TestMethod]
    public async Task PlatformFiltersPeopleWhilePreservingCombinedHoursAndActivityFiltersUseTheSelectedPeriod()
    {
        await using var fixture = new TestFixture();
        await SeedAsync(fixture);
        var controller = Controller(fixture);
        var result = Json(await controller.BrowseAsync(new() { Search = "viewer 27", Platform = ProviderKind.Jellyfin, Days = 30 }, default));
        Assert.AreEqual(2 + 300d / 3600, result.GetProperty("items")[0].GetProperty("watchHours").GetDouble(), 0.0000001);
        Assert.AreEqual(2, result.GetProperty("items")[0].GetProperty("accounts").GetArrayLength());
        var inactive = Json(await controller.BrowseAsync(new() { Activity = "inactive", Days = 1 }, default));
        Assert.AreEqual(28, inactive.GetProperty("total").GetInt32());
        var active = Json(await controller.BrowseAsync(new() { Activity = "active", Days = 1 }, default));
        Assert.AreEqual(0, active.GetProperty("total").GetInt32());
        var noPlatform = Json(await controller.BrowseAsync(new() { Platform = ProviderKind.Seerr }, default));
        Assert.AreEqual(0, noPlatform.GetProperty("total").GetInt32());
        CollectionAssert.AreEquivalent(new[] { "plex", "jellyfin" }, noPlatform.GetProperty("platforms").EnumerateArray().Select(value => value.GetString()).ToArray());
    }

    [TestMethod]
    public async Task ViewerFiltersCountsAndDetailsCannotRevealOtherPeopleOrPrivateConnectionNames()
    {
        await using var fixture = new TestFixture();
        await SeedAsync(fixture);
        await fixture.Store.WriteAsync(new LocalAccount { Id = "viewer", PersonId = "person-0", Role = "viewer" });
        var controller = Controller(fixture, "viewer");
        var result = Json(await controller.BrowseAsync(new(), default));
        Assert.AreEqual(1, result.GetProperty("totalPeople").GetInt32());
        Assert.AreEqual("person-0", result.GetProperty("items")[0].GetProperty("id").GetString());
        var hidden = Json(await controller.BrowseAsync(new() { Search = "viewer 27" }, default));
        Assert.AreEqual(0, hidden.GetProperty("total").GetInt32());
        var own = Json(await controller.ActivityAsync("person-0", 30));
        Assert.IsFalse(own.GetRawText().Contains("Private server", StringComparison.Ordinal));
        var forbidden = await Assert.ThrowsExceptionAsync<ReportingException>(() => controller.ActivityAsync("person-1", null));
        Assert.AreEqual(404, forbidden.StatusCode);
        var missing = await Assert.ThrowsExceptionAsync<ReportingException>(() => Controller(fixture).ActivityAsync("missing", null));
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
        new(fixture.Gate, fixture.Store, new AccountService(fixture.Store, new PasswordHasher<LocalAccount>(), fixture.Gate),
            fixture.Catalog, fixture.Analytics, fixture.Cleanup, new PersonActivityService(fixture.Analytics))
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim(ClaimTypes.Role, role), new Claim(ClaimTypes.NameIdentifier, "viewer")], "test")) }
            }
        };

    private static JsonElement Json(IActionResult response) => JsonSerializer.SerializeToElement(((OkObjectResult)response).Value, ModelJson.Options);
}
