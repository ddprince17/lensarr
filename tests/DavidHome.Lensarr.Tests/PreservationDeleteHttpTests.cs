using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DavidHome.Lensarr.AI.OpenAI;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Operations;
using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace DavidHome.Lensarr.Tests;

[TestClass]
[DoNotParallelize]
public sealed class PreservationDeleteHttpTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task DeleteDoesNotWaitForProviderReadAndCompletedImportCannotRestoreTheRule()
    {
        await using var app = new StartupApplicationFixture { RunBackgroundOperations = false, ConfigureServices = services => services.AddOpenAiExceptionRules() };
        await SeedAsync(app, false);
        await MediaHistoryHttpTests.StartAsync(app);
        await MediaHistoryHttpTests.SignInAsync(app, "preservation-admin", null, true);
        await app.Store.WriteAsync(new Protection { Id = "remove", Name = "Remove", ItemKey = "movie" });
        var request = await DeleteRequestAsync(app, "remove");
        using var requestLifetime = request;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Plex.Read = async ct =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(ct);
            return app.Plex.Snapshot;
        };
        await using var scope = app.Services.CreateAsyncScope();
        var import = scope.ServiceProvider.GetRequiredService<SyncService>().RefreshConnectionAsync("plex", "admin", default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Task<HttpResponseMessage>? deletion = null;
        HttpResponseMessage? response = null;
        try
        {
            var watch = Stopwatch.StartNew();
            deletion = app.Client.SendAsync(request);
            response = await deletion.WaitAsync(TimeSpan.FromSeconds(1));
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
            Assert.IsFalse(import.IsCompleted);
            Assert.IsNull(await app.Store.ReadAsync<Protection>("remove"));
            TestContext.WriteLine($"Delete HTTP {watch.Elapsed.TotalMilliseconds:F2} ms while provider read remains held.");
        }
        finally
        {
            release.TrySetResult();
            await import.WaitAsync(TimeSpan.FromSeconds(10));
            if (deletion is not null)
            {
                response ??= await deletion.WaitAsync(TimeSpan.FromSeconds(5));
                response.Dispose();
            }
        }
        Assert.IsNull(await app.Store.ReadAsync<Protection>("remove"));
        Assert.AreEqual(1, (await app.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "protection.deleted" && entry.Detail == "remove"));
    }

    [DataTestMethod]
    [DataRow("title")]
    [DataRow("library")]
    [DataRow("global")]
    public async Task IdleDeletionAndFreshListingAreBoundedForDifferentMatchCardinalities(string shape)
    {
        await using var app = new StartupApplicationFixture { RunBackgroundOperations = false, EnvironmentName = "Production", ConfigureServices = services => services.AddOpenAiExceptionRules() };
        var storageLog = new RecordingLogger<SqliteReportingStore>();
        app.ConfigureServices = services =>
        {
            services.AddOpenAiExceptionRules();
            services.AddSingleton(provider => new StartupProbeStore(new SqliteReportingStore(app.DatabasePath, storageLog,
                progress: provider.GetRequiredService<StartupState>())));
        };
        var cached = await SeedAsync(app, true);
        await MediaHistoryHttpTests.StartAsync(app);
        await MediaHistoryHttpTests.SignInAsync(app, "preservation-admin", null, true);
        var title = (await app.Store.ReadAllAsync<ContentIdentity>()).First(identity => identity.Kind == MediaKind.Movie);
        var rule = new Protection
        {
            Id = "remove",
            Name = "Synthetic removal",
            ItemKey = shape == "title" ? title.Id : null,
            Rule = shape == "title" ? null : new MetadataRule
            {
                Kinds = [MediaKind.Movie, MediaKind.Series],
                LibraryIds = shape == "library" ? [cached ? "jf:movies" : "plex:movies"] : []
            }
        };
        await app.Store.WriteAsync(rule);
        storageLog.Messages.Clear();
        using var request = await DeleteRequestAsync(app, rule.Id);
        var watch = Stopwatch.StartNew();
        using var response = await app.Client.SendAsync(request);
        var deleteMs = watch.Elapsed.TotalMilliseconds;
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
        watch.Restart();
        using var listing = await app.Client.GetAsync("/api/v1/exceptions?pageSize=24");
        var listMs = watch.Elapsed.TotalMilliseconds;
        watch.Restart();
        using var vocabulary = await app.Client.GetAsync("/api/v1/exceptions/vocabulary");
        var vocabularyMs = watch.Elapsed.TotalMilliseconds;
        listing.EnsureSuccessStatusCode();
        vocabulary.EnsureSuccessStatusCode();
        Assert.IsNull(await app.Store.ReadAsync<Protection>(rule.Id));
        TestContext.WriteLine(JsonSerializer.Serialize(new { shape, cachedSyntheticInventory = cached, deleteHttpMs = deleteMs, listingHttpMs = listMs, vocabularyHttpMs = vocabularyMs }));
        foreach (var stage in storageLog.Messages.Where(message => message.StartsWith("Storage commit completed:", StringComparison.Ordinal)))
        {
            TestContext.WriteLine(stage);
        }
        Assert.IsTrue(deleteMs < 1000, "Deleting a rule must not replay the inventory or history.");
    }

    [TestMethod]
    public async Task DeletionRetainsAdminCsrfAndRepeatedExactIdSemantics()
    {
        await using var app = new StartupApplicationFixture { RunBackgroundOperations = false, ConfigureServices = services => services.AddOpenAiExceptionRules() };
        await SeedAsync(app, false);
        await MediaHistoryHttpTests.StartAsync(app);
        await app.Store.WriteAsync(new Protection { Id = "remove", ItemKey = "movie" });
        using var anonymous = await app.Client.DeleteAsync("/api/v1/exceptions/remove");
        Assert.AreEqual(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        await MediaHistoryHttpTests.SignInAsync(app, "viewer", null, false);
        using (var request = await DeleteRequestAsync(app, "remove"))
        {
            using var viewer = await app.Client.SendAsync(request);
            Assert.AreEqual(HttpStatusCode.Forbidden, viewer.StatusCode);
        }
        await MediaHistoryHttpTests.SignInAsync(app, "preservation-admin", null, true);
        using var missingCsrf = await app.Client.DeleteAsync("/api/v1/exceptions/remove");
        Assert.AreEqual(HttpStatusCode.BadRequest, missingCsrf.StatusCode);
        Assert.IsNotNull(await app.Store.ReadAsync<Protection>("remove"));
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var request = await DeleteRequestAsync(app, "remove");
            using var response = await app.Client.SendAsync(request);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        }
        Assert.IsNull(await app.Store.ReadAsync<Protection>("remove"));
        Assert.AreEqual(2, (await app.Store.ReadAllAsync<AuditEntry>()).Count(entry => entry.Action == "protection.deleted"));
    }

    [DataTestMethod]
    [DataRow(1440)]
    [DataRow(320)]
    [DataRow(390)]
    public async Task RenderedRemovalAndFreshResultsCompleteWithoutAnOptimisticDeletion(int width)
    {
        if (Environment.GetEnvironmentVariable("LENSARR_BROWSER_TESTS") != "1" && TestContext.Properties["BrowserTests"]?.ToString() != "true")
        {
            Assert.Inconclusive("Opt in with tests/ci.runsettings after building the frontend.");
        }
        await using var app = new StartupApplicationFixture { RunBackgroundOperations = false, EnvironmentName = "Production", ConfigureServices = services => services.AddOpenAiExceptionRules() };
        var cached = await SeedAsync(app, true);
        await MediaHistoryHttpTests.StartAsync(app);
        await MediaHistoryHttpTests.SignInAsync(app, "preservation-admin", null, true);
        var title = (await app.Store.ReadAllAsync<ContentIdentity>()).First(identity => identity.Kind == MediaKind.Movie);
        await app.Store.WriteAsync(new Protection { Id = "browser-remove", Name = "Latency target exception", ItemKey = title.Id });
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "DavidHome.Lensarr.sln")))
        {
            root = Directory.GetParent(root)!.FullName;
        }
        var start = new ProcessStartInfo("node")
        {
            WorkingDirectory = root,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add("tests/browser/preservation-delete.cjs");
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { origin = app.Client.BaseAddress!.GetLeftPart(UriPartial.Authority), width, cachedSyntheticInventory = cached }));
        process.StandardInput.Close();
        try
        {
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
        }
        TestContext.WriteLine(await output);
        TestContext.WriteLine(await error);
        Assert.AreEqual(0, process.ExitCode);
        Assert.IsNull(await app.Store.ReadAsync<Protection>("browser-remove"));
    }

    private static async Task<HttpRequestMessage> DeleteRequestAsync(StartupApplicationFixture app, string id)
    {
        var session = await app.Client.GetFromJsonAsync<JsonElement>("/api/v1/auth/session");
        var request = new HttpRequestMessage(HttpMethod.Delete, "/api/v1/exceptions/" + id);
        request.Headers.Add("X-CSRF-TOKEN", session.GetProperty("csrf").GetString());
        return request;
    }

    private static async Task<bool> SeedAsync(StartupApplicationFixture app, bool allowCache)
    {
        var supplied = allowCache ? Environment.GetEnvironmentVariable("LENSARR_CLEANUP_LOAD_DATABASE") : null;
        if (!string.IsNullOrWhiteSpace(supplied))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(app.DatabasePath)!);
            await using var source = new SqliteConnection("Data Source=" + supplied + ";Mode=ReadOnly;Pooling=False");
            await using var destination = new SqliteConnection("Data Source=" + app.DatabasePath);
            await source.OpenAsync();
            await destination.OpenAsync();
            Assert.AreEqual("http://synthetic.invalid", await ScalarAsync(source, "SELECT json_extract(json,'$.baseUrl') FROM documents WHERE type='Connection' AND id='jf'"));
            Assert.AreEqual(4462L, await CountAsync(source, "SourceItem"));
            Assert.AreEqual(40482L, await CountAsync(source, "UsageCounter"));
            source.BackupDatabase(destination);
            await destination.CloseAsync();
            using var clone = new SqliteReportingStore(app.DatabasePath);
            await clone.InitializeAsync();
            var synthetic = (await clone.ReadAsync<Connection>("jf"))!;
            await clone.WriteAsync(synthetic with { LastSuccessfulSync = DateTimeOffset.UtcNow });
            return true;
        }
        await app.SeedAsync(async store =>
        {
            var connection = new Connection { Id = "plex", Name = "Synthetic Plex", Kind = ProviderKind.Plex, BaseUrl = "http://synthetic.invalid", LastSuccessfulSync = DateTimeOffset.UtcNow };
            var item = new SourceItem { Id = Identity.For("plex", "movie"), ConnectionId = "plex", ExternalId = "movie", Title = "Synthetic movie", LibraryId = "movies", LibraryName = "Movies", Kind = MediaKind.Movie };
            app.Plex.Snapshot = new() { Items = [item] };
            await store.CommitAsync([ModelJson.Change(connection), ModelJson.Change(item), ModelJson.Change(new ContentIdentity { Id = "movie", Kind = MediaKind.Movie, SourceItemIds = [item.Id] })]);
        });
        return false;
    }

    private static async Task<long> CountAsync(SqliteConnection connection, string type)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM documents WHERE type=$type";
        command.Parameters.AddWithValue("$type", type);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<string?> ScalarAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteScalarAsync() as string;
    }
}
