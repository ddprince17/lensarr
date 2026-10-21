using System.Net;
using System.Text;
using System.Text.Json;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Integrations;
using DavidHome.MediaLibrary.Reporting.Integrations.Plex;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class PlexImportTests
{
    [TestMethod]
    public async Task PlexOnlyImportsEveryHistoryPageEnrichesAccountsAndShowsRecordedPlaysWithoutInventingHours()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var connection = fixture.Connection("plex") with
        {
            LastSuccessfulSync = null,
            SecretCiphertext = "server-token",
            PlexAccountSecretCiphertext = "owner-token"
        };
        await fixture.Store.WriteAsync(connection);
        var starts = new List<int>();
        using var handler = new ResponseHandler(request =>
        {
            var cloud = request.RequestUri!.Host == "plex.tv";
            Assert.AreEqual(cloud ? "owner-token" : "server-token", request.Headers.GetValues("X-Plex-Token").Single());
            if (request.RequestUri.AbsolutePath == "/status/sessions/history/all")
            {
                Assert.IsFalse(request.RequestUri.Query.Contains("viewedAt%3E=", StringComparison.OrdinalIgnoreCase));
                starts.Add(int.Parse(request.Headers.GetValues("X-Plex-Container-Start").Single()));
            }
            return PlexImportPayloads.Read(request);
        });
        using var client = new HttpClient(handler, false);
        var connector = new PlexConnector(new PlatformHttp(client, new PlainSecrets()), new PlexUserDirectoryClient(client, new PlainSecrets()), NullLogger<PlexConnector>.Instance, FakeExceptionDiagnostics.Instance);
        var sync = new SyncService(fixture.Store, fixture.Catalog, fixture.Gate, [connector], new(false), fixture.SyncStatus, fixture.History, NullLogger<SyncService>.Instance, FakeExceptionDiagnostics.Instance);

        await sync.RefreshAsync();
        await sync.RefreshConnectionAsync("plex", "admin", default, fullHistory: true);

        CollectionAssert.AreEqual(new[] { 0, 200, 0, 200 }, starts);
        Assert.AreEqual(205, (await fixture.Store.ReadAllAsync<PlayEvent>()).Length, "A full rescan must upsert stable history keys.");
        var snapshot = await fixture.Catalog.ReadAsync();
        var title = fixture.Analytics.Titles(snapshot, new(), fixture.Now).Single();
        Assert.AreEqual(205, title.RecordedPlays);
        Assert.AreEqual(0, title.Plays);
        Assert.AreEqual(205, title.NativeHistoryPlays);
        Assert.IsNull(title.WatchHours);
        Assert.AreEqual(0, fixture.Analytics.Titles(snapshot, new(), fixture.Now, 30).Single().RecordedPlays);
        var people = fixture.Analytics.People(snapshot, new(), fixture.Now);
        Assert.AreEqual(5, people.Length, "An unidentified unused account is hidden; a shared but inactive real user stays visible.");
        var owner = people.Single(person => person.Person.Name == "Owner");
        Assert.AreEqual("owner@example.test", owner.Person.Email);
        Assert.AreEqual("1", owner.Accounts.Single().ExternalId);
        Assert.AreEqual("100", owner.Accounts.Single().ProviderAccountId);
        Assert.AreEqual(1, owner.RecordedPlays);
        Assert.AreEqual("native watch records", owner.FavoriteBasis);
        Assert.AreEqual(202, people.Single(person => person.Person.Name == "Friend").RecordedPlays);
        Assert.IsTrue(people.Single(person => person.Person.Name == "Kids").Accounts.Single().IsManaged);
        Assert.IsNull(people.Single(person => person.Person.Name == "Kids").Person.Email);
        Assert.AreEqual(1, people.Single(person => person.Person.Name == "Plex account 88").RecordedPlays);
        Assert.IsFalse(people.Any(person => person.Person.Name is "unrelated" or "Plex account 99"));
        Assert.IsFalse(JsonSerializer.Serialize(snapshot, ModelJson.Options).Contains("never-store-this-token"));
        Assert.IsTrue((await fixture.Store.ReadAllAsync<SyncRun>()).All(run => run.HistoryScope == "all-retained" && run.HistorySince is null));
    }

    [TestMethod]
    public async Task IncrementalHistoryFloorDoesNotLimitTheReportingArchive()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var connection = fixture.Connection("plex") with
        {
            SecretCiphertext = "token"
        };
        await fixture.Store.WriteAsync(connection);
        var floors = new List<string>();
        using var handler = new ResponseHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/status/sessions/history/all")
            {
                floors.Add(Uri.UnescapeDataString(request.RequestUri.Query));
            }
            return PlexImportPayloads.Read(request);
        });
        using var client = new HttpClient(handler, false);
        var connector = new PlexConnector(new PlatformHttp(client, new PlainSecrets()), new PlexUserDirectoryClient(client, new PlainSecrets()), NullLogger<PlexConnector>.Instance, FakeExceptionDiagnostics.Instance);
        var sync = new SyncService(fixture.Store, fixture.Catalog, fixture.Gate, [connector], new(false), fixture.SyncStatus, fixture.History, NullLogger<SyncService>.Instance, FakeExceptionDiagnostics.Instance);
        await sync.RefreshAsync();
        Assert.IsTrue(floors.All(query => query.Contains("viewedAt>=" + connection.LastSuccessfulSync!.Value.AddDays(-2).ToUnixTimeSeconds())));
        var run = (await fixture.Store.ReadAllAsync<SyncRun>()).Single();
        Assert.AreEqual("incremental", run.HistoryScope);
        Assert.AreEqual(connection.LastSuccessfulSync!.Value.AddDays(-2), run.HistorySince);
        Assert.AreEqual(205, (await fixture.Store.ReadAllAsync<PlayEvent>()).Length);
    }

    [TestMethod]
    public async Task UnavailableCloudDirectoryKeepsNativeHistoryAndNamesWithoutCreatingEmptyVisibleProfiles()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex") with
        {
            LastSuccessfulSync = null,
            SecretCiphertext = "private-token"
        });
        using var handler = new TestHttpHandler((request, _) => Task.FromResult(new HttpResponseMessage(request.RequestUri!.Host == "plex.tv" ? HttpStatusCode.Unauthorized : HttpStatusCode.OK)
        {
            Content = new StringContent(request.RequestUri.Host == "plex.tv" ? "private-token" : PlexImportPayloads.Read(request), Encoding.UTF8, "application/json")
        }));
        using var client = new HttpClient(handler, false);
        var connector = new PlexConnector(new PlatformHttp(client, new PlainSecrets()), new PlexUserDirectoryClient(client, new PlainSecrets()), NullLogger<PlexConnector>.Instance, FakeExceptionDiagnostics.Instance);
        var sync = new SyncService(fixture.Store, fixture.Catalog, fixture.Gate, [connector], new(false), fixture.SyncStatus, fixture.History, NullLogger<SyncService>.Instance, FakeExceptionDiagnostics.Instance);
        await sync.RefreshAsync();
        var snapshot = await fixture.Catalog.ReadAsync();
        Assert.AreEqual(205, snapshot.Events.Length);
        var people = fixture.Analytics.People(snapshot, new(), fixture.Now);
        Assert.AreEqual(4, people.Length);
        Assert.IsTrue(people.All(person => !string.IsNullOrWhiteSpace(person.Person.Name)));
        Assert.IsTrue(people.All(person => person.Person.Email is null));
        var saved = (await fixture.Store.ReadAllAsync<Connection>()).Single();
        Assert.IsNull(saved.Error);
        Assert.IsTrue(saved.Warnings.Any(warning => warning.Contains("names and emails")));
        Assert.IsFalse(saved.Warnings.Any(warning => warning.Contains("private-token")));
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DirectoryOwnershipAndXmlEntitiesCannotAttachAnotherOwnersIdentity(bool xmlEntities)
    {
        using var handler = new ResponseHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/api/v2/resources" when !xmlEntities => """[{"name":"Shared PMS","clientIdentifier":"pms","owned":false,"provides":"server","connections":[]}]""",
            "/api/users" when xmlEntities => """<!DOCTYPE users [<!ENTITY local SYSTEM "file:///etc/passwd">]><MediaContainer><User id="42" title="&local;"/></MediaContainer>""",
            _ => PlexImportPayloads.Read(request)
        });
        using var client = new HttpClient(handler, false);
        var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => new PlexUserDirectoryClient(client, new PlainSecrets())
            .ReadAsync(new Connection { Id = "plex", SecretCiphertext = "private-token" }, "pms", default));
        Assert.IsFalse(error.Message.Contains("private-token"));
        Assert.IsFalse(error.Message.Contains("root:"));
        Assert.AreEqual(xmlEntities ? 502 : 403, error.StatusCode);
    }

    [TestMethod]
    public async Task DirectoryCancellationAndUnexpectedFailuresPropagate()
    {
        using var cancellation = new CancellationTokenSource();
        using var handler = new TestHttpHandler((_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            throw new InvalidOperationException("Unexpected implementation failure");
        });
        using var client = new HttpClient(handler, false);
        var directory = new PlexUserDirectoryClient(client, new PlainSecrets());
        var connection = new Connection { Id = "plex", SecretCiphertext = "token" };
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => directory.ReadAsync(connection, "pms", default));
        cancellation.Cancel();
        await Assert.ThrowsExceptionAsync<TaskCanceledException>(() => directory.ReadAsync(connection, "pms", cancellation.Token));
    }
}
