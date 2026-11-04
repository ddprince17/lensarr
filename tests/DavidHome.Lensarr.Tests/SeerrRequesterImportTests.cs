using DavidHome.Lensarr.Integrations;
using DavidHome.Lensarr.Integrations.Seerr;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class SeerrRequesterImportTests
{
    [TestMethod]
    public async Task MissingDeletedAndUnnamedRequestersDoNotDiscardRequestEvidenceOrInventSeasonZero()
    {
        var handler = new ResponseHandler(request => request.RequestUri!.AbsolutePath == "/api/v1/status" ? """{"version":"1"}""" : """
            {"pageInfo":{"results":4},"results":[
              {"id":1,"type":"tv","status":5,"createdAt":"2026-01-02T03:04:05Z","requestedBy":null,
               "seasons":[{},null,-1,"garbage",{"seasonNumber":3},{"seasonNumber":0},3],"media":{"tmdbId":42}},
              {"id":2,"type":"movie","status":4,"requestedBy":{"displayName":"Retained without an ID"},"media":{"tmdbId":84}},
              {"id":3,"type":"movie","status":1,"requestedBy":{"id":7,"displayName":"","username":"Known username"},"media":{"tmdbId":84}},
              {"id":4,"type":"movie","requestedBy":{"id":8},"media":{"tmdbId":84}}
            ]}
            """);
        using var client = new HttpClient(handler, disposeHandler: false);
        var connector = new SeerrConnector(new PlatformHttp(client, new PlainSecrets()));
        var snapshot = await connector.ReadAsync(new() { Id = "seerr", Kind = ProviderKind.Seerr, BaseUrl = "https://local.test", SecretCiphertext = "fixture" }, null, default);

        Assert.AreEqual(4, snapshot.Requests.Count);
        Assert.AreEqual(1, snapshot.Users.Count);
        var tv = snapshot.Requests.Single(request => request.Kind == MediaKind.Series);
        Assert.AreEqual("", tv.ExternalUserId);
        Assert.IsNull(tv.RequesterName);
        CollectionAssert.AreEqual(new[] { 0, 3 }, tv.Seasons);
        Assert.AreEqual(DateTimeOffset.Parse("2026-01-02T03:04:05Z"), tv.RequestedAt);
        Assert.IsNotNull(tv.LastObservedAt);
        Assert.AreEqual("Retained without an ID", snapshot.Requests.Single(request => request.ExternalId == "2").RequesterName);
        Assert.AreEqual("Known username", snapshot.Users.Single(user => user.ExternalId == "7").Name);
        Assert.IsFalse(snapshot.Users.Any(user => user.ExternalId == "8"), "An unnamed request account must not create an invented Person during import.");
        Assert.IsNull(snapshot.Users.Single(user => user.ExternalId == "7").MediaServerUserId);
    }

    [TestMethod]
    public async Task ReimportRetainsGenuineRequesterEvidenceWhilePreservingCurrentRequestScopeAndAtomicFailures()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        await fixture.SeedAsync(fixture.Movie("plex") with { Kind = MediaKind.Series });
        var title = (await fixture.Queries.TitlesAsync(new())).Items.Single().Item;
        await fixture.Store.WriteAsync(fixture.Connection("seerr", ProviderKind.Seerr) with { SecretCiphertext = "fixture" });
        var request = new MediaRequest
        {
            Id = Identity.For("seerr", "1"),
            ConnectionId = "seerr",
            ExternalId = "1",
            ExternalUserId = "7",
            RequesterName = "Original requester",
            Kind = MediaKind.Series,
            TmdbId = "123",
            Status = "1",
            Seasons = [1],
            RequestedAt = fixture.Now.AddDays(-10)
        };
        var connector = new FakeConnector(ProviderKind.Seerr)
        {
            Snapshot = new()
            {
                Requests = [request],
                Users = [new ExternalUser { Id = Identity.For("seerr", "7"), ConnectionId = "seerr", ExternalId = "7", Name = "Original requester" }]
            }
        };
        var sync = new SyncService(fixture.Store, fixture.Catalog, fixture.Gate, [connector], new ReportingRuntime(false),
            fixture.SyncStatus, fixture.History, fixture.SamplingLogger, fixture.Diagnostics);
        await sync.RefreshConnectionAsync("seerr", "fixture", default);
        var before = (await fixture.Store.ReadAllAsync<Person>()).Length;
        connector.Snapshot = new()
        {
            Requests = [request with { ExternalUserId = "", RequesterName = null, Status = "5", Seasons = [2, 3], TvdbId = "enriched-tvdb" },
                request with { Id = Identity.For("seerr", "2"), ExternalId = "2", ExternalUserId = "", RequesterName = null, Seasons = [0] }]
        };
        await sync.RefreshConnectionAsync("seerr", "fixture", default);

        var report = await new SqliteMediaRequesterQueries(fixture.DatabasePath).ReadAsync(title.Key, new());
        var retained = report.Requests.Items.Single(item => item.Id == request.Id);
        Assert.AreEqual("Original requester", retained.Name);
        Assert.IsNotNull(retained.PersonId);
        Assert.AreEqual(RequesterIdentity.Linked, retained.Identity);
        Assert.AreEqual("Completed", retained.Status);
        CollectionAssert.AreEqual(new[] { 2, 3 }, retained.Seasons);
        var unavailable = report.Requests.Items.Single(item => item.Id != request.Id);
        Assert.AreEqual(RequesterIdentity.Unavailable, unavailable.Identity);
        Assert.IsNull(unavailable.PersonId);
        CollectionAssert.AreEqual(new[] { 0 }, unavailable.Seasons);
        Assert.AreEqual(before, (await fixture.Store.ReadAllAsync<Person>()).Length);

        connector.ReadFailure = new HttpRequestException("isolated provider failure");
        await sync.RefreshConnectionAsync("seerr", "fixture", default);
        Assert.AreEqual("5", (await fixture.Store.ReadAsync<MediaRequest>(request.Id))!.Status);
        Assert.IsNotNull((await fixture.Store.ReadAsync<Connection>("seerr"))!.Error);
        var afterFailure = await new SqliteMediaRequesterQueries(fixture.DatabasePath).ReadAsync(title.Key, new());
        Assert.AreEqual(RequestImportState.Unavailable, afterFailure.Sources.Single().State);
        Assert.AreEqual(2, afterFailure.Requests.Items.Length);
        connector.ReadFailure = null;
        connector.Snapshot = new() { Requests = [request with { ExternalUserId = "", RequesterName = null, TmdbId = "different-media" }] };
        await sync.RefreshConnectionAsync("seerr", "fixture", default);
        Assert.AreEqual("", (await fixture.Store.ReadAsync<MediaRequest>(request.Id))!.ExternalUserId, "A reused ID with a different media identity must not inherit the original requester.");
    }
}
