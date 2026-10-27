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
public sealed class DashboardViewerRankingTests
{
    [DataTestMethod]
    [DataRow(null, true)]
    [DataRow(30, true)]
    [DataRow(null, false)]
    [DataRow(30, false)]
    public async Task MostActiveViewersUseRequestedPeriodHoursBeforeSelectingFiveAndRespectEstimateSettings(int? days, bool estimates)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex") with
        {
            EstimateWatchTime = estimates
        });
        await fixture.SeedAsync(fixture.Movie("plex"));
        var viewers = new (string Id, int Plays, double? ActiveSeconds, double? RuntimeSeconds, int DaysAgo)[]
        {
            ("many-short", 20, 180, null, 2),
            ("estimated", 2, null, 3600, 2),
            ("measured-tie", 3, 3600, null, 2),
            ("estimated-tie", 2, null, 5400, 2),
            ("fewer-long", 1, 14400, null, 2),
            ("historical", 1, 36000, null, 60),
            ("unknown", 30, null, null, 2),
            ("zero", 1, 0, null, 2)
        };
        foreach (var viewer in viewers)
        {
            await fixture.Store.WriteAsync(new Person { Id = viewer.Id, Name = viewer.Id });
            await fixture.Store.WriteAsync(new ExternalUser
            {
                Id = viewer.Id,
                ConnectionId = "plex",
                ExternalId = viewer.Id,
                PersonId = viewer.Id,
                Name = viewer.Id
            });
            await fixture.Store.WriteManyAsync(Enumerable.Range(0, viewer.Plays).Select(index => new PlayEvent
            {
                Id = viewer.Id + "-" + index,
                ExternalEventId = viewer.Id + "-" + index,
                ConnectionId = "plex",
                MediaServerConnectionId = "plex",
                ExternalItemId = "1",
                ExternalUserId = viewer.Id,
                StartedAt = fixture.Now.AddDays(-viewer.DaysAgo).AddMinutes(index),
                ActiveSeconds = viewer.ActiveSeconds,
                RuntimeSeconds = viewer.RuntimeSeconds,
                Evidence = viewer.ActiveSeconds.HasValue ? EvidenceKind.DetailedSession : EvidenceKind.NativeHistory
            }));
        }
        var accounts = new AccountService(fixture.Store, new PasswordHasher<LocalAccount>(), fixture.AccountGate);
        var controller = new DashboardController(fixture.Store, accounts, fixture.Catalog, fixture.Analytics, fixture.Cleanup)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, "admin")], "test"))
                }
            }
        };

        var response = (OkObjectResult)await controller.DashboardAsync(days, default);
        var dashboard = JsonSerializer.SerializeToElement(response.Value, ModelJson.Options);
        var top = dashboard.GetProperty("topPeople").EnumerateArray().ToArray();

        string[] expected = (days, estimates) switch
        {
            (null, true) => ["historical", "fewer-long", "measured-tie", "estimated-tie", "estimated"],
            (30, true) => ["fewer-long", "measured-tie", "estimated-tie", "estimated", "many-short"],
            (null, false) => ["historical", "fewer-long", "measured-tie", "many-short", "zero"],
            _ => ["fewer-long", "measured-tie", "many-short", "zero", "unknown"]
        };
        CollectionAssert.AreEqual(expected, top.Select(person => person.GetProperty("id").GetString()).ToArray());
        if (estimates)
        {
            var estimated = top.Single(person => person.GetProperty("id").GetString() == "estimated-tie");
            Assert.AreEqual(3d, estimated.GetProperty("watchHours").GetDouble());
            Assert.AreEqual(2, estimated.GetProperty("watchTime").GetProperty("estimatedPlays").GetInt32());
        }
        else
        {
            Assert.IsTrue(top.All(person => person.GetProperty("watchTime").GetProperty("estimatedPlays").GetInt32() == 0));
        }
    }
}
