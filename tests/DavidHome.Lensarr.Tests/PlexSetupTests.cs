using System.Net;
using System.Security.Claims;
using System.Text.Json;
using DavidHome.Lensarr.Api;
using DavidHome.Lensarr.Controllers;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Integrations.Plex;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.PlexSetup;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Caching.Memory;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class PlexSetupTests
{
    private const string Pin = """{"id":12,"code":"a+b code","authToken":null}""";
    private const string AuthorizedPin = """{"id":12,"code":"a+b code","authToken":"account-private-token"}""";
    private const string Resources = """
        [
          {"name":"Home NAS","clientIdentifier":"test-server","provides":"server","owned":true,"accessToken":"resource-private-token","connections":[
            {"uri":"https://relay.test","local":false,"relay":true},
            {"uri":"https://remote.test:32400","local":false,"relay":false},
            {"uri":"http://local.test:32400/","local":true,"relay":false},
            {"uri":"https://local.test:32400","local":true,"relay":false},
            {"uri":"https://local.test:32400/","local":true,"relay":false},
            {"uri":"file:///etc/passwd","local":true},
            {"uri":"https://user:password@unsafe.test","local":true},
            {"uri":"https://unsafe.test?token=secret","local":true}
          ]},
          {"name":"Shared server","clientIdentifier":"shared","provides":"server","owned":false,"accessToken":"shared-private-token","connections":[{"uri":"https://shared.test"}]},
          {"name":"Player","clientIdentifier":"player","provides":"player","owned":true,"accessToken":"player-private-token","connections":[]},
          {"name":"Unusable","clientIdentifier":"no-token","provides":"server","owned":true,"connections":[]}
        ]
        """;

    [TestMethod]
    public async Task AuthorizationUrlPreservesPinClientIdentity()
    {
        await using var fixture = new TestFixture();
        var requests = new List<(string Product, string ClientIdentifier)>();
        using var handler = new TestHttpHandler((request, _) =>
        {
            requests.Add((request.Headers.GetValues("X-Plex-Product").Single(),
                request.Headers.GetValues("X-Plex-Client-Identifier").Single()));
            return Task.FromResult(Json(Pin));
        });
        using var client = AccountClient(handler);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var setup = Service(client, cache, TimeProvider.System, fixture.Plex);

        var started = await setup.StartAsync("admin-id", "new-plex", default);
        var url = new Uri(started.AuthorizationUrl);
        var parameters = QueryHelpers.ParseQuery(url.Fragment[1..]);
        var status = await setup.CheckAsync("admin-id", started.Id, default);

        Assert.AreEqual("https", url.Scheme);
        Assert.AreEqual("app.plex.tv", url.Host);
        Assert.AreEqual("/auth", url.AbsolutePath);
        Assert.AreEqual("", url.Query, "Authorization parameters belong in the URL fragment.");
        Assert.AreEqual("a+b code", parameters["code"].ToString());
        Assert.AreEqual("Lensarr", parameters["context[device][product]"].ToString());
        Assert.AreEqual("lensarr-new-plex", parameters["clientID"].ToString());
        Assert.AreEqual("waiting", status.State);
        Assert.AreEqual(2, requests.Count);
        foreach (var request in requests)
        {
            Assert.AreEqual(request.Product, parameters["context[device][product]"].ToString(),
                "Plex uses the authorization context as X-Plex-Product when claiming the PIN.");
            Assert.AreEqual(request.ClientIdentifier, parameters["clientID"].ToString());
        }
    }

    [TestMethod]
    public async Task AuthorizationFindsOwnedServersKeepsTokensPrivateAndConsumesSetupOnSave()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var checks = 0;
        using var handler = new TestHttpHandler(async (request, ct) =>
        {
            Assert.AreEqual("lensarr-new-plex", request.Headers.GetValues("X-Plex-Client-Identifier").Single());
            Assert.IsTrue(request.Headers.Accept.Any(header => header.MediaType == "application/json"));
            Assert.AreEqual("https", request.RequestUri!.Scheme);
            Assert.AreEqual("plex.tv", request.RequestUri.Host);
            if (request.Method == HttpMethod.Post)
            {
                Assert.AreEqual("strong=true", await request.Content!.ReadAsStringAsync(ct));
                Assert.IsFalse(request.Headers.Contains("X-Plex-Token"));
                return Json(Pin);
            }
            if (request.RequestUri.AbsolutePath.EndsWith("/pins/12", StringComparison.Ordinal))
            {
                Assert.AreEqual("?code=a%2Bb%20code", request.RequestUri.Query);
                Assert.IsFalse(request.Headers.Contains("X-Plex-Token"));
                return Json(++checks == 1 ? Pin : AuthorizedPin);
            }
            Assert.AreEqual("/api/v2/resources", request.RequestUri.AbsolutePath);
            Assert.AreEqual("account-private-token", request.Headers.GetValues("X-Plex-Token").Single());
            return Json(Resources);
        });
        using var client = AccountClient(handler);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var setup = Service(client, cache, TimeProvider.System, fixture.Plex);

        var started = await setup.StartAsync("admin-id", "new-plex", default);
        Assert.IsTrue(started.AuthorizationUrl.StartsWith("https://app.plex.tv/auth#?", StringComparison.Ordinal));
        Assert.IsTrue(started.AuthorizationUrl.Contains("code=a%2Bb%20code"));
        Assert.AreEqual("waiting", (await setup.CheckAsync("admin-id", started.Id, default)).State);
        var ready = await setup.CheckAsync("admin-id", started.Id, default);
        Assert.AreEqual("ready", ready.State);
        Assert.AreEqual("test-server", ready.Servers.Single().Id);
        CollectionAssert.AreEqual(new[] { "https://local.test:32400", "http://local.test:32400", "https://remote.test:32400", "https://relay.test" },
            ready.Servers.Single().Connections.Select(address => address.Uri).ToArray());
        Assert.IsFalse(JsonSerializer.Serialize(ready).Contains("token", StringComparison.OrdinalIgnoreCase));
        Assert.AreEqual("ready", (await setup.CheckAsync("admin-id", started.Id, default)).State);
        Assert.AreEqual(2, checks, "Once discovered, account credentials must not be fetched again.");
        fixture.Plex.Probe = (connection, _) =>
        {
            Assert.AreEqual("resource-private-token", connection.SecretCiphertext);
            return Task.FromResult(new ProbeResult("test-server", "1", [], []));
        };
        var input = Input(started.Id);

        var result = (OkObjectResult)await Controller(fixture, setup).SaveConnectionAsync("new-plex", input, default);

        Assert.IsFalse(JsonSerializer.Serialize(result.Value).Contains("private-token"));
        var saved = (await fixture.Store.ReadAsync<Connection>("new-plex"))!;
        Assert.AreEqual("Plex", saved.Name);
        Assert.AreEqual("test-server", saved.ServerIdentity);
        Assert.AreEqual("resource-private-token", saved.SecretCiphertext);
        Assert.AreEqual("account-private-token", saved.PlexAccountSecretCiphertext);
        Assert.IsNull(saved.LastSuccessfulSync);
        Assert.AreEqual(410, (await Assert.ThrowsExceptionAsync<ReportingException>(() => setup.CheckAsync("admin-id", started.Id, default))).StatusCode);
    }

    [TestMethod]
    public async Task SetupCannotBeReadByAnotherAdministratorOrUsedForAnotherConnection()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        using var handler = AuthorizedHandler();
        using var client = AccountClient(handler);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var setup = Service(client, cache, TimeProvider.System, fixture.Plex);
        var started = await setup.StartAsync("admin-id", "new-plex", default);
        await setup.CheckAsync("admin-id", started.Id, default);

        Assert.AreEqual(410, (await Assert.ThrowsExceptionAsync<ReportingException>(() => setup.CheckAsync("other-admin", started.Id, default))).StatusCode);
        setup.Cancel("other-admin", started.Id);
        Assert.AreEqual("ready", (await setup.CheckAsync("admin-id", started.Id, default)).State);
        Assert.AreEqual(409, (await Assert.ThrowsExceptionAsync<ReportingException>(() => Controller(fixture, setup).SaveConnectionAsync("different-connection", Input(started.Id), default))).StatusCode);
        Assert.AreEqual(410, (await Assert.ThrowsExceptionAsync<ReportingException>(() => Controller(fixture, setup, "other-admin").SaveConnectionAsync("new-plex", Input(started.Id), default))).StatusCode);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<Connection>()).Length);
    }

    [TestMethod]
    public async Task ExpirationReplacementAndCancellationInvalidateOnlyTheMatchingAttempt()
    {
        await using var fixture = new TestFixture();
        using var handler = AuthorizedHandler();
        using var client = AccountClient(handler);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        var setup = Service(client, cache, clock, fixture.Plex);
        var first = await setup.StartAsync("admin-id", "new-plex", default);
        var second = await setup.StartAsync("admin-id", "new-plex", default);
        Assert.AreEqual(410, (await Assert.ThrowsExceptionAsync<ReportingException>(() => setup.CheckAsync("admin-id", first.Id, default))).StatusCode);
        setup.Cancel("admin-id", first.Id);
        Assert.AreEqual("ready", (await setup.CheckAsync("admin-id", second.Id, default)).State);
        clock.Now = second.ExpiresAt.AddSeconds(1);
        Assert.AreEqual(410, (await Assert.ThrowsExceptionAsync<ReportingException>(() => setup.CheckAsync("admin-id", second.Id, default))).StatusCode);
        clock.Now = DateTimeOffset.UtcNow;
        var third = await setup.StartAsync("admin-id", "new-plex", default);
        setup.Cancel("admin-id", third.Id);
        Assert.AreEqual(410, (await Assert.ThrowsExceptionAsync<ReportingException>(() => setup.CheckAsync("admin-id", third.Id, default))).StatusCode);
    }

    [TestMethod]
    public async Task AddressDiscoveryFallsBackAfterNetworkFailureAndRejectsADifferentServerIdentity()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        using var handler = AuthorizedHandler();
        using var client = AccountClient(handler);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var setup = Service(client, cache, TimeProvider.System, fixture.Plex);
        var started = await setup.StartAsync("admin-id", "new-plex", default);
        await setup.CheckAsync("admin-id", started.Id, default);
        var attempted = new List<string>();
        fixture.Plex.Probe = (connection, _) =>
        {
            attempted.Add(connection.BaseUrl);
            Assert.AreEqual("resource-private-token", connection.SecretCiphertext);
            return attempted.Count switch
            {
                1 => Task.FromException<ProbeResult>(new HttpRequestException("Unreachable")),
                2 => Task.FromResult(new ProbeResult("other-server", "1", [], [])),
                _ => Task.FromResult(new ProbeResult("test-server", "1", [new LibraryInfo("1", "Movies", "movie")], []))
            };
        };

        var selected = await setup.SelectAsync("admin-id", started.Id, "test-server", default);

        Assert.AreEqual("https://remote.test:32400", selected.BaseUrl);
        Assert.AreEqual("Movies", selected.Libraries.Single().Name);
        Assert.AreEqual(3, attempted.Count);
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<Connection>()).Length);
    }

    [TestMethod]
    public async Task FailedServerVerificationDoesNotPersistAConnectionOrConsumeItsCredential()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        using var handler = AuthorizedHandler();
        using var client = AccountClient(handler);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var setup = Service(client, cache, TimeProvider.System, fixture.Plex);
        var started = await setup.StartAsync("admin-id", "new-plex", default);
        await setup.CheckAsync("admin-id", started.Id, default);
        fixture.Plex.Probe = (_, _) => Task.FromResult(new ProbeResult("other-server", "1", [], []));

        var failure = await Assert.ThrowsExceptionAsync<ReportingException>(() => Controller(fixture, setup).SaveConnectionAsync("new-plex", Input(started.Id), default));

        Assert.IsTrue(failure.Message.Contains("different Plex server"));
        Assert.IsNull(await fixture.Store.ReadAsync<Connection>("new-plex"));
        Assert.AreEqual("ready", (await setup.CheckAsync("admin-id", started.Id, default)).State);
    }

    [TestMethod]
    public async Task DiscoveryPreservesCallerCancellationAndUnexpectedFailures()
    {
        await using var fixture = new TestFixture();
        using var handler = AuthorizedHandler();
        using var client = AccountClient(handler);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var setup = Service(client, cache, TimeProvider.System, fixture.Plex);
        var started = await setup.StartAsync("admin-id", "new-plex", default);
        await setup.CheckAsync("admin-id", started.Id, default);
        fixture.Plex.Probe = (_, _) => throw new InvalidOperationException("Programming failure");
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => setup.SelectAsync("admin-id", started.Id, "test-server", default));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => setup.SelectAsync("admin-id", started.Id, "test-server", cancellation.Token));
    }

    private static PlexSetupService Service(HttpClient client, IMemoryCache cache, TimeProvider clock, FakeConnector connector) =>
        new(new PlexAccountClient(client), new PlexSetupSessions(cache, clock), new PlainSecrets(), clock, [connector], NullLogger<PlexSetupService>.Instance, FakeExceptionDiagnostics.Instance);
    private static ResponseHandler AuthorizedHandler() => new(request => request.RequestUri!.AbsolutePath.EndsWith("resources", StringComparison.Ordinal) ? Resources : AuthorizedPin);
    private static HttpClient AccountClient(HttpMessageHandler handler) => new(handler, disposeHandler: false) { BaseAddress = new Uri("https://plex.tv/api/v2/") };
    private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };
    private static ConnectionInput Input(string setupId) => new(ProviderKind.Plex, null, "https://local.test:32400", null, true, null, [], [], null, false, false, false,
        PlexSetupId: setupId, PlexServerId: "test-server");
    private static ConnectionsController Controller(TestFixture fixture, PlexSetupService setup, string owner = "admin-id") =>
        new(fixture.Gate, fixture.Store, new ReportingRuntime(false), fixture.Cleanup, fixture.Sync, new PlainSecrets(), setup, fixture.LibraryAccess)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, owner), new Claim(ClaimTypes.Name, "admin")], "test"))
                }
            }
        };
}
