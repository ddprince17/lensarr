using System.Net;
using System.Text;
using System.Text.Json;
using DavidHome.Lensarr.AI.OpenAI;
using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Storage.Sqlite;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Integrations;
using DavidHome.Lensarr.Integrations.Jellyfin;
using DavidHome.Lensarr.Integrations.Plex;
using DavidHome.Lensarr.Integrations.Tautulli;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Operations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class HttpClientTests
{
    private const string LibraryJson = """{"id":"library","name":"Movies","type":"movie","futureField":true}""";

    [TestMethod]
    public async Task TypedTransportReusesItsClientWithoutSharingConnectionCredentials()
    {
        var requests = 0;
        using var handler = new TestHttpHandler((request, ct) =>
        {
            requests++;
            Assert.IsTrue(request.RequestUri!.AbsolutePath.StartsWith("/base/"));
            Assert.IsTrue(request.Headers.Accept.Any(x => x.MediaType == "application/json"));
            switch (request.RequestUri.Host)
            {
                case "plex.test":
                    Assert.AreEqual("plex-key", request.Headers.GetValues("X-Plex-Token").Single());
                    Assert.IsFalse(request.Headers.Contains("X-Emby-Token"));
                    Assert.IsFalse(request.Headers.Contains("X-Api-Key"));
                    Assert.IsNull(request.Headers.Authorization);
                    Assert.AreEqual("20", request.Headers.GetValues("X-Plex-Container-Start").Single());
                    Assert.AreEqual("200", request.Headers.GetValues("X-Plex-Container-Size").Single());
                    break;
                case "jellyfin.test":
                    Assert.AreEqual("MediaBrowser", request.Headers.Authorization!.Scheme);
                    Assert.AreEqual("Token=\"jellyfin-key\"", request.Headers.Authorization.Parameter);
                    Assert.IsFalse(request.Headers.Contains("X-Emby-Token"));
                    Assert.IsFalse(request.Headers.Contains("X-Plex-Token"));
                    Assert.IsFalse(request.Headers.Contains("X-Plex-Container-Start"));
                    Assert.IsFalse(request.Headers.Contains("X-Api-Key"));
                    break;
                case "tautulli.test":
                    Assert.AreEqual("tautulli-key", request.Headers.GetValues("X-Api-Key").Single());
                    Assert.IsFalse(request.Headers.Contains("X-Plex-Token"));
                    Assert.IsFalse(request.Headers.Contains("X-Emby-Token"));
                    Assert.IsNull(request.Headers.Authorization);
                    Assert.IsTrue(request.RequestUri.Query.Contains("apikey=tautulli-key"));
                    break;
                default:
                    Assert.Fail("Unexpected provider host.");
                    break;
            }
            return Task.FromResult(JsonResponse(LibraryJson, Encoding.Unicode));
        });
        using var client = new HttpClient(handler, disposeHandler: false);
        var transport = new PlatformHttp(client, new PlainSecrets());
        var plex = Connection(ProviderKind.Plex, "plex");
        var jellyfin = Connection(ProviderKind.Jellyfin, "jellyfin");
        var tautulli = Connection(ProviderKind.Tautulli, "tautulli") with
        {
            LegacyQueryApiKey = true
        };

        foreach (var connection in new[] { plex, jellyfin, tautulli, plex })
        {
            var result = await transport.GetAsync<LibraryInfo>(connection, "status", default,
                connection.Kind == ProviderKind.Plex ? 20 : null, 200);
            Assert.AreEqual(new LibraryInfo("library", "Movies", "movie"), result);
        }

        Assert.AreEqual(4, requests);
        Assert.IsFalse(client.DefaultRequestHeaders.Any());
    }

    [DataTestMethod]
    [DataRow("null")]
    [DataRow("{\"name\":\"Movies\",\"type\":\"movie\"}")]
    [DataRow("{\"id\":null,\"name\":\"Movies\",\"type\":\"movie\"}")]
    [DataRow("{\"id\":\"library\",\"name\":null,\"type\":\"movie\"}")]
    [DataRow("{\"id\":\"library\",\"name\":\"Movies\",\"type\":\"movie\"")]
    public async Task MissingNullOrMalformedResponseFieldsFailWithSafeErrors(string json)
    {
        using var handler = new ResponseHandler(_ => json);
        using var client = new HttpClient(handler, disposeHandler: false);
        var transport = new PlatformHttp(client, new PlainSecrets());

        var error = await Assert.ThrowsExceptionAsync<ReportingException>(() =>
            transport.GetAsync<LibraryInfo>(Connection(ProviderKind.Plex, "plex"), "status", default));

        Assert.AreEqual(502, error.StatusCode);
        Assert.IsFalse(error.Message.Contains("plex-key"));
        Assert.IsFalse(error.Message.Contains("https://"));
    }

    [TestMethod]
    public async Task CancellingAResponseBodyReadDisposesTheStreamAndLeavesTheClientUsable()
    {
        await using var stream = new BlockingReadStream();
        var requests = 0;
        using var handler = new TestHttpHandler((request, ct) => Task.FromResult(++requests == 1
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) }
            : JsonResponse(LibraryJson)));
        using var client = new HttpClient(handler, disposeHandler: false);
        var transport = new PlatformHttp(client, new PlainSecrets());
        using var cancellation = new CancellationTokenSource();
        var connection = Connection(ProviderKind.Plex, "plex");
        var reading = transport.GetAsync<LibraryInfo>(connection, "status", cancellation.Token);

        await stream.Started.WaitAsync(TimeSpan.FromSeconds(10));
        cancellation.Cancel();
        try
        {
            await reading;
            Assert.Fail("The in-flight body read must be cancelled.");
        }
        catch (OperationCanceledException)
        {
        }

        Assert.IsTrue(stream.Disposed);
        Assert.AreEqual("library", (await transport.GetAsync<LibraryInfo>(connection, "status", default)).Id);
    }

    [TestMethod]
    public async Task OversizedAndFailedResponsesAreRejectedBeforeDeserialization()
    {
        var requests = 0;
        using var handler = new TestHttpHandler((request, ct) =>
        {
            var response = JsonResponse("provider-secret");
            if (++requests == 1)
            {
                response.Content.Headers.ContentLength = 64L * 1024 * 1024 + 1;
            }
            else
            {
                response.StatusCode = HttpStatusCode.Unauthorized;
            }
            return Task.FromResult(response);
        });
        using var client = new HttpClient(handler, disposeHandler: false);
        var transport = new PlatformHttp(client, new PlainSecrets());
        var connection = Connection(ProviderKind.Plex, "plex");

        var large = await Assert.ThrowsExceptionAsync<ReportingException>(() =>
            transport.GetAsync<LibraryInfo>(connection, "status", default));
        var failed = await Assert.ThrowsExceptionAsync<PlatformResponseException>(() =>
            transport.GetAsync<LibraryInfo>(connection, "status", default));

        Assert.IsTrue(large.Message.Contains("size"));
        Assert.AreEqual(HttpStatusCode.Unauthorized, failed.ProviderStatusCode);
        Assert.IsFalse(failed.Message.Contains("provider-secret"));
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PlexTypedProbeAcceptsTextAndIntegerLibraryIdentifiers(bool numeric)
    {
        using var handler = new ResponseHandler(request => request.RequestUri!.AbsolutePath.EndsWith("identity")
            ? """{"MediaContainer":{"machineIdentifier":"pms","version":"1"}}"""
            : "{\"MediaContainer\":{\"Directory\":[{\"key\":" + (numeric ? "2" : "\"2\"") +
                ",\"title\":\"Movies\",\"type\":\"movie\"}]}}");
        using var client = new HttpClient(handler, disposeHandler: false);
        var transport = new PlatformHttp(client, new PlainSecrets());

        var result = await new PlexConnector(transport, new PlexUserDirectoryClient(client, new PlainSecrets()), NullLogger<PlexConnector>.Instance, FakeExceptionDiagnostics.Instance).ProbeAsync(Connection(ProviderKind.Plex, "plex"), default);

        Assert.AreEqual("pms", result.ServerIdentity);
        Assert.AreEqual("2", result.Libraries.Single().Id);
    }

    [TestMethod]
    public async Task PlexTypedProbeAllowsAnExplicitlyEmptyLibraryList()
    {
        using var handler = new ResponseHandler(request => request.RequestUri!.AbsolutePath.EndsWith("identity")
            ? """{"MediaContainer":{"machineIdentifier":"pms"}}"""
            : """{"MediaContainer":{"size":0}}""");
        using var client = new HttpClient(handler, disposeHandler: false);
        var transport = new PlatformHttp(client, new PlainSecrets());

        var result = await new PlexConnector(transport, new PlexUserDirectoryClient(client, new PlainSecrets()), NullLogger<PlexConnector>.Instance, FakeExceptionDiagnostics.Instance).ProbeAsync(Connection(ProviderKind.Plex, "plex"), default);

        Assert.AreEqual(0, result.Libraries.Length);
    }

    [DataTestMethod]
    [DataRow(ProviderKind.Plex, "{\"MediaContainer\":null}")]
    [DataRow(ProviderKind.Plex, "{\"MediaContainer\":{\"machineIdentifier\":\"pms\",\"Directory\":[null]}}")]
    [DataRow(ProviderKind.Plex, "{\"MediaContainer\":{\"machineIdentifier\":\"pms\"}}")]
    [DataRow(ProviderKind.Jellyfin, "[null]")]
    [DataRow(ProviderKind.Tautulli, "{\"response\":null}")]
    [DataRow(ProviderKind.Tautulli, "{\"response\":{\"result\":\"success\",\"data\":null}}")]
    public async Task IncompatibleProbePayloadsFailInsteadOfInventingAnEmptyCatalog(ProviderKind kind, string json)
    {
        using var handler = new ResponseHandler(request => kind == ProviderKind.Jellyfin &&
            request.RequestUri!.AbsolutePath.EndsWith("System/Info") ? """{"Id":"server"}""" : json);
        using var client = new HttpClient(handler, disposeHandler: false);
        var transport = new PlatformHttp(client, new PlainSecrets());
        IPlatformConnector connector = kind switch
        {
            ProviderKind.Plex => new PlexConnector(transport, new PlexUserDirectoryClient(client, new PlainSecrets()), NullLogger<PlexConnector>.Instance, FakeExceptionDiagnostics.Instance),
            ProviderKind.Jellyfin => new JellyfinConnector(transport, NullLogger<JellyfinConnector>.Instance, FakeExceptionDiagnostics.Instance),
            ProviderKind.Tautulli => new TautulliConnector(transport),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };

        var error = await Assert.ThrowsExceptionAsync<ReportingException>(() =>
            connector.ProbeAsync(Connection(kind, "provider"), default));

        Assert.AreEqual(502, error.StatusCode);
    }

    [TestMethod]
    public async Task RegisteredOpenAiClientReadsTypedOutputAndUsesEachRequestsCurrentKey()
    {
        var requests = 0;
        var draft = new
        {
            rule = new
            {
                match = "any",
                genres = new[] { "Animation" },
                tags = Array.Empty<string>(),
                collections = Array.Empty<string>(),
                ratings = Array.Empty<string>(),
                libraryIds = Array.Empty<string>(),
                kinds = Array.Empty<string>()
            },
            explanation = "Preserve animation.",
            unresolvedTerms = Array.Empty<string>()
        };
        using var handler = new TestHttpHandler(async (request, ct) =>
        {
            requests++;
            Assert.AreEqual("https://api.openai.com/v1/responses", request.RequestUri!.ToString());
            Assert.AreEqual("Bearer", request.Headers.Authorization!.Scheme);
            Assert.AreEqual("key-" + requests, request.Headers.Authorization.Parameter);
            using var body = await JsonDocument.ParseAsync(await request.Content!.ReadAsStreamAsync(ct), cancellationToken: ct);
            Assert.IsFalse(body.RootElement.GetProperty("store").GetBoolean());
            Assert.IsTrue(body.RootElement.GetProperty("text").GetProperty("format").GetProperty("strict").GetBoolean());
            return JsonResponse(JsonSerializer.Serialize(new
            {
                status = "completed",
                output = new object[]
                {
                    new { type = "reasoning" },
                    new { type = "message", content = new[] { new { type = "output_text", text = JsonSerializer.Serialize(draft, ModelJson.Options) } } }
                }
            }));
        });
        var services = new ServiceCollection();
        services.AddSingleton<ISecretProtector, PlainSecrets>();
        services.AddOpenAiExceptionRules();
        SetHandler<IExceptionRuleInterpreter>(services, handler);
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var interpreter = scope.ServiceProvider.GetRequiredService<IExceptionRuleInterpreter>();
        var vocabulary = new RuleVocabulary(["Animation"], [], [], [], []);

        foreach (var key in new[] { "key-1", "key-2" })
        {
            var result = await interpreter.InterpretAsync("Keep animated movies", vocabulary,
                new AppSettings { AiEnabled = true, AiModel = "configured-model", AiKeyCiphertext = key }, default);
            CollectionAssert.AreEqual(new[] { "Animation" }, result.Rule.Genres);
        }

        Assert.IsInstanceOfType<OpenAiRuleInterpreter>(interpreter);
        Assert.AreEqual(2, requests);
    }

    [DataTestMethod]
    [DataRow("null")]
    [DataRow("{}")]
    [DataRow("{\"status\":null}")]
    [DataRow("{\"status\":\"incomplete\"}")]
    [DataRow("{\"status\":\"completed\",\"output\":[null]}")]
    [DataRow("{\"status\":\"completed\",\"output\":[{\"content\":[null]}]}")]
    [DataRow("{\"status\":\"completed\",\"output\":[{\"content\":[{\"type\":\"refusal\"}]}]}")]
    [DataRow("{\"status\":\"completed\",\"output\":[{\"content\":[{\"type\":\"output_text\",\"text\":\"{}\"}]}]}")]
    public async Task UnusableOpenAiResponsesFailWithoutExposingTheCredential(string json)
    {
        using var handler = new ResponseHandler(_ => json);
        using var client = new HttpClient(handler, disposeHandler: false);
        var interpreter = new OpenAiRuleInterpreter(client, new PlainSecrets());

        var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => interpreter.InterpretAsync(
            "Keep animated movies", new RuleVocabulary([], [], [], [], []),
            new AppSettings { AiEnabled = true, AiModel = "configured-model", AiKeyCiphertext = "private-test-key" }, default));

        Assert.AreEqual(502, error.StatusCode);
        Assert.IsFalse(error.Message.Contains("private-test-key"));
    }

    [TestMethod]
    public async Task BackgroundJobsResolveFreshScopedClientsAfterTheRequestScopeEnds()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        using var handler = new ResponseHandler(_ => LibraryJson);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IReportingStore>(fixture.Store);
        services.AddSingleton<IReportingQueries>(fixture.Queries);
        services.AddSingleton<INoticeRecipientResolutions>(new SqliteNoticeRecipientResolutions(fixture.DatabasePath, fixture.Clock));
        services.AddSingleton<INoticeOutbox>(new SqliteNoticeOutbox(fixture.DatabasePath));
        services.AddSingleton<IReadinessOutbox>(new SqliteReadinessOutbox(fixture.DatabasePath));
        services.AddSingleton<IKeepRequestStore>(fixture.KeepRequests);
        services.AddSingleton<ICleanupPlanOwnership>(fixture.Ownership);
        services.AddSingleton<ICleanupReviewStore>(fixture.CleanupReviews);
        services.AddSingleton<ILibraryAccessQueries>(new DavidHome.Lensarr.Storage.Sqlite.SqliteLibraryAccessQueries(fixture.DatabasePath));
        services.AddSingleton<IPublicNoticeQueries>(fixture.NoticeQueries);
        services.AddSingleton<INoticeProtection>(fixture.NoticeProtection);
        services.AddSingleton<ISyncHistoryStore>(fixture.HistoryStore);
        services.AddSingleton<IReportSender>(fixture.Sender);
        services.AddSingleton<IReportRenderer>(fixture.Renderer);
        services.AddSingleton<ISecretProtector, PlainSecrets>();
        services.AddSingleton(new ReportingRuntime(true));
        services.AddLensarrCore();
        services.AddMediaPlatformIntegrations();
        services.AddOpenAiExceptionRules();
        var startup = new StartupState(TimeProvider.System);
        startup.Finish("ready");
        services.AddSingleton(startup);
        services.AddSingleton<BackgroundOperations>();
        services.AddScoped<ScopeProbe>();
        SetHandler<PlatformHttp>(services, handler);
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });
        Assert.ThrowsException<InvalidOperationException>(() => provider.GetRequiredService<SyncService>());
        var worker = provider.GetRequiredService<BackgroundOperations>();
        var results = new[]
        {
            new TaskCompletionSource<(ScopeProbe Probe, SyncService Sync, PlatformHttp Http, OperationGate Gate)>(TaskCreationOptions.RunContinuationsAsynchronously),
            new TaskCompletionSource<(ScopeProbe Probe, SyncService Sync, PlatformHttp Http, OperationGate Gate)>(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        SyncService requestSync;
        ScopeProbe requestProbe;
        await using (var request = provider.CreateAsyncScope())
        {
            requestSync = request.ServiceProvider.GetRequiredService<SyncService>();
            requestProbe = request.ServiceProvider.GetRequiredService<ScopeProbe>();
            foreach (var completion in results)
            {
                worker.Enqueue(async (operation, ct) =>
                {
                    var probe = operation.GetRequiredService<ScopeProbe>();
                    var sync = operation.GetRequiredService<SyncService>();
                    var http = operation.GetRequiredService<PlatformHttp>();
                    await http.GetAsync<LibraryInfo>(Connection(ProviderKind.Plex, "plex"), "status", ct);
                    completion.TrySetResult((probe, sync, http, operation.GetRequiredService<OperationGate>()));
                });
            }
        }
        Assert.IsTrue(requestProbe.Disposed.IsCompleted);

        await worker.StartAsync(default);
        try
        {
            var first = await results[0].Task.WaitAsync(TimeSpan.FromSeconds(10));
            var second = await results[1].Task.WaitAsync(TimeSpan.FromSeconds(10));
            await first.Probe.Disposed.WaitAsync(TimeSpan.FromSeconds(10));
            await second.Probe.Disposed.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.AreNotSame(requestSync, first.Sync);
            Assert.AreNotSame(first.Sync, second.Sync);
            Assert.AreNotSame(first.Http, second.Http);
            Assert.AreSame(first.Gate, second.Gate);
            Assert.AreEqual(2, handler.Paths.Count);
        }
        finally
        {
            await worker.StopAsync(default);
        }
    }

    [TestMethod]
    public async Task SynchronizationStatusRemainsSharedAndClearsAfterCancellation()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Plex.Read = async ct =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return fixture.Plex.Snapshot;
        };
        var services = new ServiceCollection();
        services.AddSingleton<IReportingStore>(fixture.Store);
        services.AddSingleton<IReportingQueries>(fixture.Queries);
        services.AddSingleton<INoticeOutbox>(new SqliteNoticeOutbox(fixture.DatabasePath));
        services.AddSingleton<IReadinessOutbox>(new SqliteReadinessOutbox(fixture.DatabasePath));
        services.AddSingleton<IKeepRequestStore>(fixture.KeepRequests);
        services.AddSingleton<ICleanupPlanOwnership>(fixture.Ownership);
        services.AddSingleton<ICleanupReviewStore>(fixture.CleanupReviews);
        services.AddSingleton<IPublicNoticeQueries>(fixture.NoticeQueries);
        services.AddSingleton<INoticeProtection>(fixture.NoticeProtection);
        services.AddSingleton(fixture.Catalog);
        services.AddSingleton(fixture.Gate);
        services.AddSingleton<IPlatformConnector>(fixture.Plex);
        services.AddSingleton(new ReportingRuntime(false));
        services.AddSingleton<SyncStatus>();
        services.AddSingleton(fixture.History);
        services.AddSingleton<IExceptionDiagnostics>(fixture.Diagnostics);
        services.AddLogging();
        services.AddScoped<SyncService>();
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await using var first = provider.CreateAsyncScope();
        await using var second = provider.CreateAsyncScope();
        var importing = first.ServiceProvider.GetRequiredService<SyncService>();
        var observing = second.ServiceProvider.GetRequiredService<SyncService>();
        using var cancellation = new CancellationTokenSource();
        var work = importing.RefreshAsync(cancellation.Token);

        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.IsTrue(observing.Running);
            Assert.IsTrue(provider.GetRequiredService<SyncStatus>().Running);
        }
        finally
        {
            cancellation.Cancel();
            try
            {
                await work;
                Assert.Fail("The import must be cancelled.");
            }
            catch (OperationCanceledException)
            {
            }
        }

        Assert.IsFalse(importing.Running);
        Assert.IsFalse(observing.Running);
    }

    private static Connection Connection(ProviderKind kind, string host) => new()
    {
        Id = host,
        Kind = kind,
        BaseUrl = "https://" + host + ".test/base",
        SecretCiphertext = host + "-key"
    };

    private static HttpResponseMessage JsonResponse(string json, Encoding? encoding = null) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, encoding ?? Encoding.UTF8, "application/json")
    };

    private static void SetHandler<TClient>(IServiceCollection services, HttpMessageHandler handler) =>
        services.Configure<HttpClientFactoryOptions>(typeof(TClient).Name, options =>
            options.HttpMessageHandlerBuilderActions.Add(builder => builder.PrimaryHandler = handler));
}
