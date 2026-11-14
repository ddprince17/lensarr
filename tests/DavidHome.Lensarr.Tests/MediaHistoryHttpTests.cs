using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Security;
using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class MediaHistoryHttpTests
{
    private const string Password = "synthetic-history-password";

    [TestMethod]
    public async Task AdminWithoutPersonGetsFourThenTwoDistinctChronologicalRecordsAndExactFilters()
    {
        await using var app = new StartupApplicationFixture();
        var roots = await SeedAsync(app);
        await StartAsync(app);
        await SignInAsync(app, "admin", null, true);
        var session = await app.Client.GetFromJsonAsync<JsonElement>("/api/v1/auth/session");
        Assert.AreEqual(JsonValueKind.Null, session.GetProperty("personId").ValueKind);
        var route = Route(roots[0], roots[0]);
        var first = await ReadAsync(app, route);
        Assert.AreEqual(4, first.Items.Length);
        Assert.AreEqual(4, first.PageSize);
        Assert.IsTrue(first.HasMore);
        var second = await ReadAsync(app, route + "?cursor=" + Uri.EscapeDataString(first.NextCursor!));
        Assert.AreEqual(2, second.Items.Length);
        Assert.IsFalse(second.HasMore);
        var all = first.Items.Concat(second.Items).ToArray();
        CollectionAssert.AreEqual(Enumerable.Range(0, 6).Select(i => "play-" + i).ToArray(), all.Select(r => r.Id).ToArray());
        Assert.AreEqual(6, all.Select(r => r.Id).Distinct().Count());
        Assert.IsTrue(all.All(r => r.PersonName is "Alice" or "Bob" && r.ConnectionName == "Synthetic Plex"));
        Assert.IsTrue(all.All(r => r.SeriesKey == roots[0] && r.Provider == ProviderKind.Plex && r.WatchTime.KnownHours > 0));
        Assert.IsTrue(all.All(r => r.SeasonNumber is 0 or 1 && r.EpisodeNumber == 1));
        var bob = await ReadAsync(app, route + "?viewer=bOb");
        Assert.AreEqual(3, bob.Items.Length);
        Assert.IsTrue(bob.Items.All(r => r.PersonId == "bob"));
        var query = new SqliteTvBrowseQueries(app.DatabasePath);
        var seasons = await query.SeasonsAsync(roots[0], new(), default);
        var season = seasons.Items.Single(s => s.SeasonNumber == 1).Key;
        var filtered = await ReadAsync(app, route + "?seasonScopeKey=" + season + "&viewer=alice");
        CollectionAssert.AreEqual(new[] { "play-4" }, filtered.Items.Select(r => r.Id).ToArray());
        var episode = (await query.ReadAsync("episodes", "1", new() { TitleKey = roots[0] }, null, default)).Items.First().Key;
        var exact = await ReadAsync(app, Route(roots[0], episode));
        Assert.AreEqual(3, exact.Items.Length);
        Assert.IsTrue(exact.Items.All(r => r.SeasonNumber == 1 && r.EpisodeNumber == 1));
        await StatusAsync(app, Route(roots[1], episode), HttpStatusCode.NotFound);
        await StatusAsync(app, Route(roots[0], episode) + "?seasonScopeKey=" + season, HttpStatusCode.BadRequest);
        await StatusAsync(app, route + "?viewer=Alice&cursor=" + Uri.EscapeDataString(first.NextCursor!), HttpStatusCode.BadRequest);
        await StatusAsync(app, Route(roots[0], episode) + "?cursor=" + Uri.EscapeDataString(first.NextCursor!), HttpStatusCode.BadRequest);
        var capped = await ReadAsync(app, route + "?pageSize=96");
        Assert.AreEqual(4, capped.Items.Length);
        await app.Store.WriteAsync(new SourceItem
        {
            Id = "extra",
            ConnectionId = "plex",
            ExternalId = "extra",
            Kind = MediaKind.Episode,
            SeriesExternalId = "show-0",
            SeriesTitle = "Show 0000",
            Title = "Extra",
            SeasonNumber = 1,
            EpisodeNumber = 90
        });
        await StatusAsync(app, route + "?cursor=" + Uri.EscapeDataString(first.NextCursor!), HttpStatusCode.Conflict);
        Assert.AreEqual(0, app.Plex.Deletes);
    }

    [TestMethod]
    public async Task RealIdentityLinkedViewerCannotEscapeSelfWithFiltersOrAnAdminCursorAndGuestIsDenied()
    {
        await using var app = new StartupApplicationFixture();
        var roots = await SeedAsync(app);
        await StartAsync(app);
        var route = Route(roots[0], roots[0]);
        using (var anonymous = await app.Client.GetAsync(route))
        {
            Assert.IsTrue(anonymous.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Redirect);
        }
        await SignInAsync(app, "admin", null, true);
        var admin = await ReadAsync(app, route);
        await SignInAsync(app, "linked", "alice", false);
        var self = await ReadAsync(app, route);
        Assert.AreEqual(3, self.Items.Length);
        Assert.IsTrue(self.Items.All(r => r.PersonId == "alice" && r.PersonName == "Alice" && r.ConnectionName == "Plex"));
        Assert.AreEqual(0, (await ReadAsync(app, route + "?viewer=Bob")).Items.Length);
        Assert.AreEqual(0, (await ReadAsync(app, route + "?personId=bob")).Items.Length);
        await StatusAsync(app, route + "?viewer=Bob&cursor=" + Uri.EscapeDataString(admin.NextCursor!), HttpStatusCode.BadRequest);
        await StatusAsync(app, route + "?cursor=" + Uri.EscapeDataString(admin.NextCursor!), HttpStatusCode.BadRequest);
        using var details = await app.Client.GetAsync("/api/v1/people/alice/activity?pageSize=24");
        Assert.AreEqual(HttpStatusCode.OK, details.StatusCode);
        var wider = await details.Content.ReadFromJsonAsync<JsonElement>();
        Assert.AreEqual(4, wider.GetProperty("activity").GetProperty("items").GetArrayLength(), "People history must retain other roots.");
        await SignInAsync(app, "guest", null, false);
        await StatusAsync(app, route, HttpStatusCode.Forbidden);
        await StatusAsync(app, "/api/v1/tv/" + roots[0] + "/history/seasons", HttpStatusCode.Forbidden);
    }

    [TestMethod]
    public async Task MovieUsesCanonicalRootAndRejectsSeasonFiltering()
    {
        await using var app = new StartupApplicationFixture();
        await using var data = new TestFixture();
        await app.SeedAsync(async store =>
        {
            await store.WriteAsync(data.Connection("plex"));
            await store.WriteAsync(data.Movie("plex", "film"));
            await store.WriteAsync(new Person { Id = "viewer", Name = "Viewer", NameOverridden = true });
            await store.WriteAsync(new ExternalUser { Id = "account", ConnectionId = "plex", ExternalId = "viewer", PersonId = "viewer" });
            await store.WriteAsync(new PlayEvent
            {
                Id = "movie-play",
                ExternalEventId = "movie-play",
                ConnectionId = "plex",
                MediaServerConnectionId = "plex",
                ExternalItemId = "film",
                ExternalUserId = "viewer",
                StartedAt = data.Now,
                ActiveSeconds = 1200,
                Evidence = EvidenceKind.DetailedSession
            });
        });
        await StartAsync(app);
        await SignInAsync(app, "admin", null, true);
        var query = new SqliteTvBrowseQueries(app.DatabasePath);
        var root = (await new SqliteReportingQueries(app.DatabasePath).TitlesAsync(new() { Kind = "movie" })).Items.Single().Item.Key;
        var records = await ReadAsync(app, Route(root, root));
        Assert.AreEqual("movie-play", records.Items.Single().Id);
        Assert.IsNull(records.Items[0].SeasonNumber);
        Assert.IsNull(records.Items[0].SeriesKey);
        await StatusAsync(app, Route(root, root) + "?seasonScopeKey=anything", HttpStatusCode.BadRequest);
        await StatusAsync(app, "/api/v1/tv/" + root + "/history/seasons", HttpStatusCode.BadRequest);
    }

    [TestMethod]
    public async Task UnlinkedProviderViewerRetainsDisplayNameAndCanBeFilteredByAdministrator()
    {
        await using var app = new StartupApplicationFixture();
        var roots = await SeedAsync(app);
        await app.SeedAsync(async store =>
        {
            await store.WriteAsync(new ExternalUser { Id = "unlinked-account", ConnectionId = "plex", ExternalId = "unlinked", Name = "Retained viewer" });
            await store.WriteAsync(new PlayEvent
            {
                Id = "unlinked-play",
                ExternalEventId = "unlinked-play",
                ConnectionId = "plex",
                MediaServerConnectionId = "plex",
                ExternalItemId = "show-0-ep-0",
                ExternalUserId = "unlinked",
                StartedAt = DateTimeOffset.UtcNow.AddDays(-1),
                ActiveSeconds = 1200,
                Evidence = EvidenceKind.DetailedSession
            });
        });
        await StartAsync(app);
        await SignInAsync(app, "admin", null, true);
        var page = await ReadAsync(app, Route(roots[0], roots[0]) + "?viewer=retained");
        Assert.AreEqual("unlinked-play", page.Items.Single().Id);
        Assert.AreEqual("Retained viewer", page.Items[0].PersonName);
    }

    internal static async Task<string[]> SeedAsync(StartupApplicationFixture app)
    {
        await using var data = new TestFixture();
        var seed = await TvBrowseFixture.SeedAsync(data, 2, 31, unknown: false);
        var plays = Enumerable.Range(0, 6).Select(i => new PlayEvent
        {
            Id = "play-" + i,
            ExternalEventId = "event-" + i,
            ConnectionId = "plex",
            MediaServerConnectionId = "plex",
            ExternalItemId = i < 3 ? "show-0-ep-0" : "show-0-ep-30",
            ExternalUserId = i % 2 == 0 ? "a" : "b",
            StartedAt = data.Now.AddHours(-i),
            ActiveSeconds = 1200,
            ProgressPercent = 80,
            Evidence = EvidenceKind.DetailedSession
        }).Append(new PlayEvent
        {
            Id = "unrelated",
            ExternalEventId = "unrelated",
            ConnectionId = "plex",
            MediaServerConnectionId = "plex",
            ExternalItemId = "show-1-ep-0",
            ExternalUserId = "a",
            StartedAt = data.Now.AddHours(-10),
            ActiveSeconds = 1000,
            Evidence = EvidenceKind.DetailedSession
        });
        await app.SeedAsync(async store =>
        {
            await store.WriteManyAsync((await data.Store.ReadAllAsync<Connection>()).Select(c => c with { Name = "Synthetic Plex" }));
            await store.WriteManyAsync(await data.Store.ReadAllAsync<SourceItem>());
            await store.WriteManyAsync(await data.Store.ReadAllAsync<ContentIdentity>());
            await store.WriteManyAsync([new Person { Id = "alice", Name = "Alice" }, new Person { Id = "bob", Name = "Bob" }]);
            await store.WriteManyAsync([
                new ExternalUser { Id = "a", ConnectionId = "plex", ExternalId = "a", PersonId = "alice" },
                new ExternalUser { Id = "b", ConnectionId = "plex", ExternalId = "b", PersonId = "bob" }
            ]);
            await store.WriteManyAsync(plays);
        });
        return seed.Roots;
    }

    internal static async Task StartAsync(StartupApplicationFixture app)
    {
        app.Control.ReleaseAll();
        await app.StartAsync();
        Assert.IsTrue(await app.State.WaitAsync(default).WaitAsync(TimeSpan.FromSeconds(30)));
    }

    internal static async Task SignInAsync(StartupApplicationFixture app, string name, string? person, bool admin)
    {
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = new ApplicationUser { UserName = name, PersonId = person };
            (await users.CreateAsync(user, Password)).RequireSuccess();
            (await users.AddToRoleAsync(user, admin ? ApplicationRoles.Administrator : ApplicationRoles.Viewer)).RequireSuccess();
        }
        var session = await app.Client.GetFromJsonAsync<JsonElement>("/api/v1/auth/session");
        using var login = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login") { Content = JsonContent.Create(new { username = name, password = Password }) };
        login.Headers.Add("X-CSRF-TOKEN", session.GetProperty("csrf").GetString());
        using var response = await app.Client.SendAsync(login);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static string Route(string root, string scope) => "/api/v1/tv/" + Uri.EscapeDataString(root) + "/scopes/" + Uri.EscapeDataString(scope) + "/history";

    private static async Task<CursorPage<MediaHistoryRecord>> ReadAsync(StartupApplicationFixture app, string route)
    {
        using var response = await app.Client.GetAsync(route);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<CursorPage<MediaHistoryRecord>>(ModelJson.Options))!;
    }

    private static async Task StatusAsync(StartupApplicationFixture app, string route, HttpStatusCode expected)
    {
        using var response = await app.Client.GetAsync(route);
        Assert.AreEqual(expected, response.StatusCode, await response.Content.ReadAsStringAsync());
    }
}
