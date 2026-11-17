using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
[DoNotParallelize]
public sealed class WebApplicationTests
{
    private static Process? server;
    private static string temporaryPath = "";
    private static string dataPath = "";
    private static string baseUrl = "";
    private static string repository = "";
    private static string? publishedPath;
    private static HttpClient admin = null!;
    private static string adminCsrf = "";
    private const string AdminPassword = "test-admin-password-123";

    [ClassInitialize]
    public static async Task StartAsync(TestContext context)
    {
        repository = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(repository, "DavidHome.Lensarr.sln")))
        {
            repository = Directory.GetParent(repository)?.FullName ?? throw new InvalidOperationException("Repository root not found.");
        }
        temporaryPath = Path.Combine(Path.GetTempPath(), "library-web-tests-" + Guid.NewGuid().ToString("N"));
        dataPath = OperatingSystem.IsLinux() ? Path.Combine(temporaryPath, "Lensarr") : temporaryPath;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        baseUrl = "http://127.0.0.1:" + port;
        publishedPath = Environment.GetEnvironmentVariable("LENSARR_WEB_TEST_PUBLISH_PATH");
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = publishedPath ?? Path.Combine(repository, "src", "DavidHome.Lensarr"),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        start.ArgumentList.Add(Path.Combine(publishedPath ?? AppContext.BaseDirectory, "DavidHome.Lensarr.dll"));
        start.Environment["ASPNETCORE_URLS"] = baseUrl;
        start.Environment["ASPNETCORE_ENVIRONMENT"] = publishedPath is null ? "Development" : "Production";
        start.Environment["Reporting__DemoMode"] = "true";
        start.Environment["Reporting__SyncHistoryRetentionDays"] = "7";
        if (OperatingSystem.IsLinux())
        {
            start.Environment.Remove("Reporting__DataPath");
            start.Environment["XDG_DATA_HOME"] = temporaryPath;
        }
        else
        {
            start.Environment["Reporting__DataPath"] = dataPath;
        }
        start.Environment["Logging__LogLevel__Default"] = "Warning";
        server = Process.Start(start) ?? throw new InvalidOperationException("Could not start web application.");
        var logs = new System.Text.StringBuilder();
        server.OutputDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                lock (logs)
                {
                    logs.AppendLine(e.Data);
                }
            }
        };
        server.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                lock (logs)
                {
                    logs.AppendLine(e.Data);
                }
            }
        };
        server.BeginOutputReadLine();
        server.BeginErrorReadLine();
        admin = Client(adminCookies);
        var ready = false;
        var readinessElapsed = Stopwatch.StartNew();
        var readinessAttempts = 0;
        HttpStatusCode? lastReadinessStatus = null;
        for (var i = 0; i < 150; i++)
        {
            if (server.HasExited)
            {
                break;
            }
            try
            {
                readinessAttempts++;
                using var response = await admin.GetAsync("/ready");
                lastReadinessStatus = response.StatusCode;
                ready = response.IsSuccessStatusCode;
            }
            catch (HttpRequestException exception)
            {
                lock (logs)
                {
                    logs.AppendLine(exception.ToString());
                }
            }
            if (ready)
            {
                break;
            }
            await Task.Delay(200);
        }
        var childExited = server.HasExited;
        var childState = childExited ? $"exited with code {server.ExitCode}" : "still running";
        Assert.IsTrue(ready, $"Web fixture child {childState}; readiness probes={readinessAttempts}; " +
            $"elapsed={readinessElapsed.ElapsedMilliseconds}ms; last HTTP status={lastReadinessStatus?.ToString() ?? "none"}." +
            Environment.NewLine + logs);
        Assert.IsTrue(File.Exists(Path.Combine(dataPath, "demo.db")));
        Assert.IsTrue(File.Exists(Path.Combine(dataPath, "demo-identity.db")));
        Assert.IsTrue(Directory.Exists(Path.Combine(dataPath, "keys")));
        if (!OperatingSystem.IsWindows())
        {
            Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(dataPath));
        }
        adminCsrf = await CsrfAsync(admin);
        using var missingCsrf = await SendAsync(admin, "/api/v1/auth/setup", HttpMethod.Post, new
        {
            username = "admin",
            password = AdminPassword
        }, null);
        Assert.AreEqual(HttpStatusCode.BadRequest, missingCsrf.StatusCode);
        if (Environment.GetEnvironmentVariable("LENSARR_BROWSER_TESTS") == "1" || context.Properties["BrowserTests"]?.ToString() == "true")
        {
            await RunBrowserAsync("tests/browser/setup.cjs", context);
            using var login = await SendAsync(admin, "/api/v1/auth/login", HttpMethod.Post, new
            {
                username = "admin",
                password = AdminPassword
            }, adminCsrf);
            Assert.AreEqual(HttpStatusCode.OK, login.StatusCode, await login.Content.ReadAsStringAsync());
        }
        else
        {
            using var setup = await SendAsync(admin, "/api/v1/auth/setup", HttpMethod.Post, new
            {
                username = "admin",
                password = AdminPassword
            }, adminCsrf);
            Assert.AreEqual(HttpStatusCode.OK, setup.StatusCode, await setup.Content.ReadAsStringAsync() + Environment.NewLine + logs);
        }
        adminCsrf = await CsrfAsync(admin);
        var session = await admin.GetFromJsonAsync<JsonElement>("/api/v1/auth/session");
        Assert.IsTrue(session.GetProperty("authenticated").GetBoolean());
        Assert.IsFalse(session.GetProperty("setupRequired").GetBoolean());
        Assert.AreEqual("admin", session.GetProperty("role").GetString());
    }

    private static readonly CookieContainer adminCookies = new();

    private static HttpClient Client(CookieContainer? cookies = null) => new(new HttpClientHandler { CookieContainer = cookies ?? new CookieContainer(), AllowAutoRedirect = false })
    {
        BaseAddress = new Uri(baseUrl),
        Timeout = TimeSpan.FromSeconds(60)
    };

    [TestMethod]
    public async Task DiscoverHttpBindsExplicitSeasonAcrossMultiSeasonGetAndPolicyPost()
    {
        using var store = new SqliteReportingStore(Path.Combine(dataPath, "demo.db"));
        var template = (await store.ReadAllAsync<SourceItem>()).First(source => source.Kind == MediaKind.Series);
        var key = "http-discovery-season-scope";
        var root = template with
        {
            Id = key + "-root",
            ExternalId = key + "-root",
            Title = "Season route regression",
            Files = [],
            ProviderIds = [],
            ContentGuid = null,
            SourceAddedAt = DateTimeOffset.UtcNow.AddYears(-10),
            FirstObservedAt = DateTimeOffset.UtcNow.AddYears(-10)
        };
        var coordinates = new (int? Season, int? Episode)[] { (0, 1), (1, 1), (1, 2), (2, 1), (null, null) };
        var leaves = coordinates.Select((coordinate, index) => root with
        {
            Id = key + "-episode-" + index,
            ExternalId = key + "-episode-" + index,
            Kind = MediaKind.Episode,
            Title = "Route episode " + index,
            SeriesExternalId = root.ExternalId,
            SeriesTitle = root.Title,
            SeasonNumber = coordinate.Season,
            EpisodeNumber = coordinate.Episode,
            EpisodeEndNumber = null,
            ItemDeletionVerified = true,
            Files = [new("/synthetic/season-route/" + index + ".mkv", 1000)]
        }).ToArray();
        var identity = new ContentIdentity { Id = key, Kind = MediaKind.Series, SourceItemIds = [root.Id] };
        try
        {
            await store.CommitAsync(new[] { root }.Concat(leaves).Select(ModelJson.Change).Append(ModelJson.Change(identity)));
            foreach (var preview in new[] { false, true })
            {
                var route = "/api/v1/tv/discover" + (preview ? "/preview" : "") + "?view=episodes&kind=series&titleKey=" + key + "&pageSize=1";
                async Task<JsonElement> PageAsync(string suffix, HttpStatusCode status = HttpStatusCode.OK)
                {
                    using var response = preview ? await SendAsync(admin, route + suffix, HttpMethod.Post,
                        new CleanupPolicy { IncludeNeverPlayed = true }, adminCsrf) : await admin.GetAsync(route + suffix);
                    Assert.AreEqual(status, response.StatusCode, await response.Content.ReadAsStringAsync());
                    return JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync());
                }
                var first = await PageAsync("&season=1");
                Assert.AreEqual(2L, first.GetProperty("totalCount").GetInt64());
                Assert.AreEqual(1, first.GetProperty("items")[0].GetProperty("seasonNumber").GetInt32());
                Assert.IsTrue(first.GetProperty("hasMore").GetBoolean());
                var cursor = Uri.EscapeDataString(first.GetProperty("nextCursor").GetString()!);
                var next = await PageAsync("&season=1&cursor=" + cursor);
                Assert.AreEqual(2L, next.GetProperty("totalCount").GetInt64());
                Assert.IsFalse(next.GetProperty("hasMore").GetBoolean());
                Assert.AreNotEqual(first.GetProperty("items")[0].GetProperty("key").GetString(), next.GetProperty("items")[0].GetProperty("key").GetString());
                var specials = await PageAsync("&season=0");
                Assert.AreEqual(1L, specials.GetProperty("totalCount").GetInt64());
                Assert.AreEqual(0, specials.GetProperty("items")[0].GetProperty("seasonNumber").GetInt32());
                if (preview)
                {
                    Assert.IsTrue(first.GetProperty("items")[0].GetProperty("preparedSelection").GetProperty("complete").GetBoolean());
                    var hiddenUnknown = await PageAsync("&season=unknown");
                    Assert.AreEqual(0L, hiddenUnknown.GetProperty("totalCount").GetInt64());
                }
                var unknown = await PageAsync("&season=unknown" + (preview ? "&showBlocked=true" : ""));
                Assert.AreEqual(1L, unknown.GetProperty("totalCount").GetInt64());
                Assert.AreEqual(JsonValueKind.Null, unknown.GetProperty("items")[0].GetProperty("seasonNumber").ValueKind);
                var all = await PageAsync("");
                Assert.AreEqual(preview ? 4L : 5L, all.GetProperty("totalCount").GetInt64());
                var conflict = await PageAsync("&season=1&search=season2");
                Assert.AreEqual(0L, conflict.GetProperty("totalCount").GetInt64());
                var wrongCopy = await PageAsync("&season=1&sourceItemId=" + leaves[3].Id);
                Assert.AreEqual(0L, wrongCopy.GetProperty("totalCount").GetInt64());
                foreach (var suffix in new[] { "&season=0", "&season=unknown", "" })
                {
                    await PageAsync(suffix + "&cursor=" + cursor, HttpStatusCode.BadRequest);
                }
                await PageAsync("&season=-1", HttpStatusCode.BadRequest);
            }
        }
        finally
        {
            await store.CommitAsync(new[] { root }.Concat(leaves).Select(source => new StoredChange(nameof(SourceItem), source.Id, null))
                .Append(new StoredChange(nameof(ContentIdentity), identity.Id, null)));
        }
    }

    [TestMethod]
    public async Task DiscoveryAndScopeOverviewHttpKeepExactEnvelopeAndPrivateLazySections()
    {
        var page = await admin.GetFromJsonAsync<JsonElement>("/api/v1/tv/discover?view=grouped&pageSize=2");
        Assert.AreEqual(2, page.GetProperty("items").GetArrayLength());
        var hit = page.GetProperty("items")[0];
        var key = hit.GetProperty("key").GetString();
        Assert.AreEqual(key, hit.GetProperty("item").GetProperty("key").GetString());
        Assert.AreEqual(0, hit.GetProperty("path").GetArrayLength());
        Assert.AreEqual(JsonValueKind.Null, hit.GetProperty("eligibility").GetProperty("policyEligible").ValueKind);
        var route = "/api/v1/tv/" + Uri.EscapeDataString(key!) + "/scopes/" + Uri.EscapeDataString(key!);
        var overview = await admin.GetFromJsonAsync<JsonElement>(route + "/overview");
        Assert.AreEqual(key, overview.GetProperty("scope").GetProperty("key").GetString());
        Assert.AreEqual(key, overview.GetProperty("item").GetProperty("key").GetString());
        Assert.AreEqual(0, overview.GetProperty("parents").GetArrayLength());
        foreach (var section in new[] { "viewers", "files", "requesters" })
        {
            using var response = await admin.GetAsync(route + "/" + section + "?pageSize=1");
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
            using var anonymous = Client();
            using var denied = await anonymous.GetAsync(route + "/" + section);
            Assert.AreEqual(HttpStatusCode.Unauthorized, denied.StatusCode);
        }
        using var missing = await admin.GetAsync(route + "-missing/overview");
        Assert.AreEqual(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [TestMethod]
    public async Task TvHierarchyHttpBindsFiniteInventoryAndPagesExactSeasonHistory()
    {
        var library = await admin.GetFromJsonAsync<JsonElement>("/api/v1/library?kind=series&pageSize=12");
        var root = library.GetProperty("items").EnumerateArray().First(item => !item.GetProperty("protectedItem").GetBoolean()).GetProperty("key").GetString()!;
        var policy = new CleanupPolicy { IncludeNeverPlayed = true };
        var route = "/api/v1/tv/" + Uri.EscapeDataString(root);
        using var seasons = await SendAsync(admin, route + "/seasons/preview?pageSize=1", HttpMethod.Post, policy, adminCsrf);
        Assert.AreEqual(HttpStatusCode.OK, seasons.StatusCode, await seasons.Content.ReadAsStringAsync());
        var group = JsonSerializer.Deserialize<JsonElement>(await seasons.Content.ReadAsStringAsync()).GetProperty("items")[0];
        Assert.IsTrue(group.GetProperty("complete").GetBoolean());
        Assert.AreEqual(8, group.GetProperty("episodeCount").GetInt32());
        Assert.IsTrue(group.GetProperty("item").GetProperty("sources").EnumerateArray()
            .All(source => source.GetProperty("files").GetArrayLength() == 1), "Each exact episode copy must describe only its own files.");
        using var episodes = await SendAsync(admin, route + "/seasons/1/episodes/preview?pageSize=12", HttpMethod.Post, policy, adminCsrf);
        Assert.AreEqual(HttpStatusCode.OK, episodes.StatusCode, await episodes.Content.ReadAsStringAsync());
        var node = JsonSerializer.Deserialize<JsonElement>(await episodes.Content.ReadAsStringAsync()).GetProperty("items").EnumerateArray().First(item => item.GetProperty("eligible").GetBoolean());
        var key = node.GetProperty("key").GetString()!;
        using var missing = await SendAsync(admin, "/api/v1/cleanup/batches", HttpMethod.Post, new { name = "Missing finite review", policy, itemKeys = new[] { key } }, adminCsrf);
        Assert.AreEqual(HttpStatusCode.Conflict, missing.StatusCode);
        using var stale = await SendAsync(admin, "/api/v1/cleanup/batches", HttpMethod.Post, new { name = "Stale finite review", policy, itemKeys = new[] { key }, scopeFingerprints = new Dictionary<string, string> { [key] = "stale" } }, adminCsrf);
        Assert.AreEqual(HttpStatusCode.Conflict, stale.StatusCode);
        using var created = await SendAsync(admin, "/api/v1/cleanup/batches", HttpMethod.Post, new { name = "HTTP exact episode", policy, itemKeys = new[] { key }, scopeFingerprints = new Dictionary<string, string> { [key] = node.GetProperty("fingerprint").GetString()! } }, adminCsrf);
        Assert.AreEqual(HttpStatusCode.OK, created.StatusCode, await created.Content.ReadAsStringAsync());
        var batch = JsonSerializer.Deserialize<JsonElement>(await created.Content.ReadAsStringAsync());
        Assert.AreEqual("episode", batch.GetProperty("targets")[0].GetProperty("scopeKind").GetString());
        Assert.AreEqual(1, batch.GetProperty("targets")[0].GetProperty("episodeLabels").GetArrayLength());
        var people = await admin.GetFromJsonAsync<JsonElement>("/api/v1/people/choices?pageSize=1");
        var person = people.GetProperty("items")[0].GetProperty("id").GetString();
        using var history = await admin.GetAsync(route + "/seasons/1/history/" + person + "?pageSize=1");
        Assert.AreEqual(HttpStatusCode.OK, history.StatusCode, await history.Content.ReadAsStringAsync());
        var page = JsonSerializer.Deserialize<JsonElement>(await history.Content.ReadAsStringAsync());
        Assert.IsTrue(page.GetProperty("items").GetArrayLength() <= 1);
        using var anonymous = Client();
        using var denied = await anonymous.GetAsync(route + "/seasons/1/history/" + person);
        Assert.AreEqual(HttpStatusCode.Unauthorized, denied.StatusCode);
        using var cancelled = await SendAsync(admin, "/api/v1/cleanup/batches/" + batch.GetProperty("id").GetString() + "/cancel", HttpMethod.Post, new { }, adminCsrf);
        Assert.AreEqual(HttpStatusCode.OK, cancelled.StatusCode);
    }

    [TestMethod]
    public async Task CleanupHttpLifecycleValidatesWaitRecipientsAndRequiresFinalReview()
    {
        using var preview = await SendAsync(admin, "/api/v1/cleanup/preview?pageSize=12", HttpMethod.Post,
            new CleanupPolicy { IncludeNeverPlayed = true }, adminCsrf);
        Assert.AreEqual(HttpStatusCode.OK, preview.StatusCode);
        var candidates = JsonSerializer.Deserialize<JsonElement>(await preview.Content.ReadAsStringAsync());
        var key = candidates.GetProperty("items").EnumerateArray().First(item => item.GetProperty("eligible").GetBoolean()).GetProperty("item").GetProperty("key").GetString();
        using var created = await SendAsync(admin, "/api/v1/cleanup/batches", HttpMethod.Post,
            new { name = "HTTP lifecycle validation", policy = new CleanupPolicy { IncludeNeverPlayed = true }, itemKeys = new[] { key } }, adminCsrf);
        Assert.AreEqual(HttpStatusCode.OK, created.StatusCode);
        var id = JsonSerializer.Deserialize<JsonElement>(await created.Content.ReadAsStringAsync()).GetProperty("id").GetString();
        var route = "/api/v1/cleanup/batches/" + id;
        var settings = await admin.GetFromJsonAsync<JsonElement>("/api/v1/settings");
        var requireNotices = settings.GetProperty("requireNotices").GetBoolean();
        foreach (var days in new[] { -1, 366 })
        {
            using var invalid = await SendAsync(admin, route + "/prepare-notices", HttpMethod.Post,
                new { noticeDays = days, readyEmail = "", requireNotices, notifyByEmail = false }, adminCsrf);
            Assert.AreEqual(HttpStatusCode.BadRequest, invalid.StatusCode, await invalid.Content.ReadAsStringAsync());
        }
        foreach (var recipient in new[] { "", "invalid-address" })
        {
            using var invalid = await SendAsync(admin, route + "/prepare-notices", HttpMethod.Post,
                new { noticeDays = 0, readyEmail = recipient, requireNotices, notifyByEmail = true }, adminCsrf);
            Assert.AreEqual(HttpStatusCode.BadRequest, invalid.StatusCode);
            StringAssert.Contains(await invalid.Content.ReadAsStringAsync(), "recipient");
        }
        using var missingCsrf = await SendAsync(admin, route + "/prepare-notices", HttpMethod.Post,
            new { noticeDays = 0, readyEmail = "", requireNotices, notifyByEmail = false }, null);
        Assert.AreEqual(HttpStatusCode.BadRequest, missingCsrf.StatusCode);
        using var prepared = await SendAsync(admin, route + "/prepare-notices", HttpMethod.Post,
            new { noticeDays = 0, readyEmail = "", requireNotices, notifyByEmail = false }, adminCsrf);
        Assert.AreEqual(HttpStatusCode.OK, prepared.StatusCode, await prepared.Content.ReadAsStringAsync());
        var plan = JsonSerializer.Deserialize<JsonElement>(await prepared.Content.ReadAsStringAsync());
        Assert.AreEqual(0, plan.GetProperty("noticeDays").GetInt32());
        if (requireNotices)
        {
            Assert.AreEqual("notices", plan.GetProperty("status").GetString());
            Assert.AreEqual(JsonValueKind.Null, plan.GetProperty("deleteAfter").ValueKind);
            using var confirmed = await SendAsync(admin, route + "/notices", HttpMethod.Post, new { confirmation = "NOTICES SENT" }, adminCsrf);
            Assert.AreEqual(HttpStatusCode.OK, confirmed.StatusCode);
        }
        using var missingReview = await SendAsync(admin, route + "/execute", HttpMethod.Post, new { confirmation = "DELETE MEDIA", reviewId = "not-a-review" }, adminCsrf);
        Assert.AreEqual(HttpStatusCode.Conflict, missingReview.StatusCode, await missingReview.Content.ReadAsStringAsync());
        using var invalidConfirmation = await SendAsync(admin, route + "/execute", HttpMethod.Post, new { confirmation = "SEND NOTICES", reviewId = "not-a-review" }, adminCsrf);
        Assert.AreEqual(HttpStatusCode.BadRequest, invalidConfirmation.StatusCode);
        using var cancelled = await SendAsync(admin, route + "/cancel", HttpMethod.Post, new { }, adminCsrf);
        Assert.AreEqual(HttpStatusCode.OK, cancelled.StatusCode);
        var state = JsonSerializer.Deserialize<JsonElement>(await cancelled.Content.ReadAsStringAsync());
        Assert.AreEqual("cancelled", state.GetProperty("status").GetString());
        using var active = await admin.GetAsync("/api/v1/cleanup/batches?activity=active&search=HTTP%20lifecycle%20validation");
        Assert.AreEqual(0, JsonSerializer.Deserialize<JsonElement>(await active.Content.ReadAsStringAsync()).GetProperty("items").GetArrayLength());
    }

    [TestMethod]
    public async Task FrontendBundlesUseContentHashesCompressionAndImmutableCaching()
    {
        using var client = Client();
        var html = await client.GetStringAsync("/");
        var assets = Regex.Matches(html, """(?:src|href)=["']?(?<path>/dist/app\.[a-f0-9]{12}\.(?:js|css))(?=["'\s>])""");
        Assert.AreEqual(2, assets.Count, "The HTML must reference both content-hashed bundles.");
        foreach (Match asset in assets)
        {
            var path = asset.Groups["path"].Value;
            using var originalRequest = new HttpRequestMessage(HttpMethod.Get, path);
            originalRequest.Headers.AcceptEncoding.ParseAdd("identity");
            using var response = await client.SendAsync(originalRequest);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            Assert.AreEqual(path.EndsWith(".css", StringComparison.Ordinal) ? "text/css" : "text/javascript", response.Content.Headers.ContentType!.MediaType);
            Assert.AreEqual(0, response.Content.Headers.ContentEncoding.Count);
            var original = await response.Content.ReadAsByteArrayAsync();
            if (publishedPath is not null && path.EndsWith(".js", StringComparison.Ordinal))
            {
                var javascript = System.Text.Encoding.UTF8.GetString(original);
                Assert.IsFalse(Regex.IsMatch(javascript, @"\n[ \t]+(?:<|[.?@][A-Za-z])"),
                    "The served production bundle still contains indented Lit HTML templates.");
                Assert.IsFalse(javascript.Contains("webpackBootstrap", StringComparison.Ordinal),
                    "The served production bundle contains Webpack's development runtime.");
            }

            foreach (var encoding in publishedPath is null ? new[] { "gzip" } : new[] { "gzip", "br" })
            {
                using var compressedRequest = new HttpRequestMessage(HttpMethod.Get, path);
                compressedRequest.Headers.AcceptEncoding.ParseAdd(encoding);
                using var compressed = await client.SendAsync(compressedRequest);
                Assert.AreEqual(HttpStatusCode.OK, compressed.StatusCode);
                Assert.IsTrue(compressed.Content.Headers.ContentEncoding.Contains(encoding), $"Missing {encoding} encoding for {path}: {compressed}");
                Assert.IsTrue(compressed.Headers.Vary.Contains("Accept-Encoding", StringComparer.OrdinalIgnoreCase));
                var bytes = await compressed.Content.ReadAsByteArrayAsync();
                if (publishedPath is not null)
                {
                    Assert.IsTrue(bytes.Length < original.Length);
                }

                await using Stream decoder = encoding == "br"
                    ? new BrotliStream(new MemoryStream(bytes), CompressionMode.Decompress)
                    : new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress);
                using var decoded = new MemoryStream();
                await decoder.CopyToAsync(decoded);
                CollectionAssert.AreEqual(original, decoded.ToArray());
            }

            if (publishedPath is null)
            {
                Assert.IsTrue(response.Headers.CacheControl!.NoCache);
            }
            else
            {
                Assert.IsTrue(response.Headers.CacheControl!.Public);
                Assert.AreEqual(TimeSpan.FromDays(365), response.Headers.CacheControl.MaxAge);
                Assert.IsTrue(response.Headers.CacheControl.Extensions.Any(value => value.Name == "immutable"));
            }

            using var conditionalRequest = new HttpRequestMessage(HttpMethod.Get, path);
            conditionalRequest.Headers.AcceptEncoding.ParseAdd("identity");
            Assert.IsNotNull(response.Headers.ETag);
            conditionalRequest.Headers.IfNoneMatch.Add(response.Headers.ETag);
            using var unchanged = await client.SendAsync(conditionalRequest);
            Assert.AreEqual(HttpStatusCode.NotModified, unchanged.StatusCode);
        }
    }

    [TestMethod]
    public async Task FrontendEntryPointRevalidatesWhileSessionResponsesStayPrivate()
    {
        using var client = Client();
        foreach (var path in new[] { "/", "/people", "/dist/index.html" })
        {
            using var response = await client.GetAsync(path);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            Assert.AreEqual("text/html", response.Content.Headers.ContentType!.MediaType);
            Assert.IsTrue(response.Headers.CacheControl!.NoCache);
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/session");
        request.Headers.AcceptEncoding.ParseAdd("br, gzip");
        using var session = await client.SendAsync(request);
        Assert.AreEqual(HttpStatusCode.OK, session.StatusCode);
        Assert.IsTrue(session.Headers.CacheControl!.NoStore);
        Assert.IsFalse(session.Headers.CacheControl.Public);
        Assert.AreEqual(0, session.Content.Headers.ContentEncoding.Count);

        using var missing = await client.GetAsync("/dist/missing.js");
        Assert.AreEqual(HttpStatusCode.NotFound, missing.StatusCode);
        using var invalidScope = await SendAsync(admin, "/api/v1/sync/demo-seerr?fullHistory=true", HttpMethod.Post, new
        {
        }, adminCsrf);
        Assert.AreEqual(HttpStatusCode.BadRequest, invalidScope.StatusCode);
        using var invalidBoolean = await SendAsync(admin, "/api/v1/sync/demo-plex?fullHistory=invalid", HttpMethod.Post, new
        {
        }, adminCsrf);
        Assert.AreEqual(HttpStatusCode.BadRequest, invalidBoolean.StatusCode);
        using var rescan = await SendAsync(admin, "/api/v1/sync/demo-plex?fullHistory=true", HttpMethod.Post, new
        {
        }, adminCsrf);
        Assert.AreEqual(HttpStatusCode.Accepted, rescan.StatusCode);
        Assert.IsFalse(missing.Headers.CacheControl?.Public ?? false);
    }

    [TestMethod]
    public async Task ArtworkResponsesRetainPrivateCachingAndConditionalRequestsAcrossTheHttpPipeline()
    {
        using var store = new SqliteReportingStore(Path.Combine(dataPath, "demo.db"));
        var original = (await store.ReadAllAsync<SourceItem>()).First(source => source.Kind == MediaKind.Movie);
        var bytes = ArtworkFixture.Png;
        var image = new CachedImage(Identity.For("http-artwork-cache-test"), Convert.ToHexStringLower(SHA256.HashData(bytes)));
        var files = new FileArtworkStore(Path.Combine(dataPath, "artwork"), NullLogger<FileArtworkStore>.Instance);
        await files.SaveAsync(new ArtworkCacheEntry
        {
            Image = image,
            Url = "https://fixture.example.test/poster",
            ContentType = "image/png",
            DownloadedAt = DateTimeOffset.UtcNow.AddMinutes(-1)
        }, bytes, default);
        try
        {
            await store.WriteAsync(original with
            {
                PosterImage = image
            });
            var path = $"/api/v1/artwork/{image.Key}?v={image.Hash}";
            using var first = await admin.GetAsync(path);
            Assert.AreEqual(HttpStatusCode.OK, first.StatusCode);
            Assert.IsTrue(first.Headers.CacheControl!.Private);
            Assert.IsFalse(first.Headers.CacheControl.NoStore);
            Assert.AreEqual(TimeSpan.FromDays(1), first.Headers.CacheControl.MaxAge);
            Assert.AreEqual('"' + image.Hash + '"', first.Headers.ETag!.ToString());
            CollectionAssert.AreEqual(bytes, await first.Content.ReadAsByteArrayAsync());
            StringAssert.Contains(first.Headers.GetValues("Content-Security-Policy").Single(), "img-src 'self' data: blob:");

            using var conditional = new HttpRequestMessage(HttpMethod.Get, path);
            conditional.Headers.IfNoneMatch.Add(first.Headers.ETag);
            using var unchanged = await admin.SendAsync(conditional);
            Assert.AreEqual(HttpStatusCode.NotModified, unchanged.StatusCode);
            Assert.IsTrue(unchanged.Headers.CacheControl!.Private);
            Assert.IsFalse(unchanged.Headers.CacheControl.NoStore);
            Assert.AreEqual(0, (await unchanged.Content.ReadAsByteArrayAsync()).Length);

            using var head = await admin.SendAsync(new HttpRequestMessage(HttpMethod.Head, path));
            Assert.AreEqual(HttpStatusCode.OK, head.StatusCode);
            Assert.IsTrue(head.Headers.CacheControl!.Private);
            Assert.AreEqual(bytes.Length, head.Content.Headers.ContentLength);

            using var anonymous = Client();
            using var denied = await anonymous.GetAsync(path);
            Assert.AreEqual(HttpStatusCode.Unauthorized, denied.StatusCode);
            Assert.IsTrue(denied.Headers.CacheControl!.NoStore);
            using var session = await admin.GetAsync("/api/v1/auth/session");
            Assert.IsTrue(session.Headers.CacheControl!.NoStore);
        }
        finally
        {
            await store.WriteAsync(original);
        }
    }

    [TestMethod]
    public async Task VersionedSessionReportsSupportedVersionsAndHealthIsVersionNeutral()
    {
        using var client = Client();
        foreach (var version in new[] { "1", "1.0" })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v{version}/auth/session?api-version=2.0");
            request.Headers.Add("api-version", "2.0");
            using var response = await client.SendAsync(request);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            Assert.IsTrue(response.Headers.GetValues("api-supported-versions").Contains("1.0"));
            var session = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.IsFalse(session.GetProperty("authenticated").GetBoolean());
            Assert.IsFalse(string.IsNullOrWhiteSpace(session.GetProperty("csrf").GetString()));
        }
        using var health = await client.GetAsync("/health");
        Assert.AreEqual(HttpStatusCode.OK, health.StatusCode);
        Assert.IsFalse(health.Headers.Contains("api-supported-versions"));
        Assert.AreEqual("healthy", (await health.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
    }

    [TestMethod]
    public async Task UnsupportedApiVersionCannotRunAnActionAndReturnsJson()
    {
        using var response = await SendAsync(admin, "/api/v2/auth/logout", HttpMethod.Post, new
        {
        }, adminCsrf);
        Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
        Assert.AreEqual("application/json", response.Content.Headers.ContentType!.MediaType);
        Assert.AreEqual("API route not found.", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        var session = await admin.GetFromJsonAsync<JsonElement>("/api/v1/auth/session");
        Assert.IsTrue(session.GetProperty("authenticated").GetBoolean());
    }

    [TestMethod]
    public async Task UnversionedMalformedAndUnknownApiRoutesReturnJsonInsteadOfTheFrontend()
    {
        using var client = Client();
        foreach (var path in new[] { "/api/auth/session", "/api/vbad/auth/session", "/api/v1/missing-resource" })
        {
            using var response = await client.GetAsync(path);
            Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
            Assert.AreEqual("application/json", response.Content.Headers.ContentType!.MediaType);
            Assert.AreEqual("API route not found.", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        }
    }

    [TestMethod]
    public async Task MissingOrNullRequiredInputReturnsBadRequest()
    {
        using var client = Client();
        var csrf = await CsrfAsync(client);
        foreach (var body in new[] { new { password = AdminPassword }, (object)new { username = (string?)null, password = AdminPassword } })
        {
            using var response = await SendAsync(client, "/api/v1/auth/login", HttpMethod.Post, body, csrf);
            Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        }
    }
    private static async Task<string> CsrfAsync(HttpClient client)
    {
        var session = await client.GetFromJsonAsync<JsonElement>("/api/v1/auth/session");
        return session.GetProperty("csrf").GetString()!;
    }
    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string path, HttpMethod method, object body, string? csrf)
    {
        using var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body, options: ModelJson.Options) };
        if (csrf is not null)
        {
            request.Headers.Add("X-CSRF-TOKEN", csrf);
        }
        return await client.SendAsync(request);
    }

    [TestMethod]
    public async Task ApiRequiresAuthenticationAndCsrfAndCompletedSetupCannotBeReopened()
    {
        using var anonymous = Client();
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/dashboard")).StatusCode);
        var noCsrf = await SendAsync(anonymous, "/api/v1/auth/login", HttpMethod.Post, new
        {
            username = "admin",
            password = AdminPassword
        }, null);
        Assert.AreEqual(HttpStatusCode.BadRequest, noCsrf.StatusCode);
        var repeatedSetup = await SendAsync(anonymous, "/api/v1/auth/setup", HttpMethod.Post, new
        {
            username = "second",
            password = AdminPassword
        }, await CsrfAsync(anonymous));
        Assert.AreEqual(HttpStatusCode.Conflict, repeatedSetup.StatusCode);
    }

    [TestMethod]
    public async Task PlexSetupUsesVersionedAdminRoutesCsrfAndDemoIsolation()
    {
        using var anonymous = Client();
        using var unauthorized = await SendAsync(anonymous, "/api/v1/connections/plex/setup", HttpMethod.Post, new
        {
            connectionId = "new-plex"
        }, null);
        Assert.AreEqual(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        using var noCsrf = await SendAsync(admin, "/api/v1/connections/plex/setup", HttpMethod.Post, new
        {
            connectionId = "new-plex"
        }, null);
        Assert.AreEqual(HttpStatusCode.BadRequest, noCsrf.StatusCode);
        using var unknownVersion = await SendAsync(admin, "/api/v2/connections/plex/setup", HttpMethod.Post, new
        {
            connectionId = "new-plex"
        }, adminCsrf);
        Assert.AreEqual(HttpStatusCode.NotFound, unknownVersion.StatusCode);
        using var isolated = await SendAsync(admin, "/api/v1/connections/plex/setup", HttpMethod.Post, new
        {
            connectionId = "new-plex"
        }, adminCsrf);
        Assert.AreEqual(HttpStatusCode.BadRequest, isolated.StatusCode);
        Assert.IsTrue((await isolated.Content.ReadAsStringAsync()).Contains("isolated demo"));
    }

    [TestMethod]
    public async Task SmtpTestsRequireAdminCsrfAndDemoIsolationWithoutSavingDrafts()
    {
        var input = new
        {
            smtp = new
            {
                host = "smtp.draft.example.test",
                port = 587,
                security = "starttls",
                username = "draft-user",
                password = "never-return-smtp-test-password",
                fromAddress = "sender@example.test",
                fromName = "Lensarr test"
            },
            recipient = "recipient@example.test"
        };
        const string path = "/api/v1/settings/smtp/test";
        using var anonymous = Client();
        using var unauthorized = await SendAsync(anonymous, path, HttpMethod.Post, input, null);
        Assert.AreEqual(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        using var noCsrf = await SendAsync(admin, path, HttpMethod.Post, input, null);
        Assert.AreEqual(HttpStatusCode.BadRequest, noCsrf.StatusCode);
        using var unknownVersion = await SendAsync(admin, "/api/v2/settings/smtp/test", HttpMethod.Post, input, adminCsrf);
        Assert.AreEqual(HttpStatusCode.NotFound, unknownVersion.StatusCode);
        foreach (var body in new object[] { new { recipient = "recipient@example.test" }, new { smtp = input.smtp }, new { smtp = (object?)null, input.recipient }, new { input.smtp, recipient = (string?)null } })
        {
            using var invalid = await SendAsync(admin, path, HttpMethod.Post, body, adminCsrf);
            Assert.AreEqual(HttpStatusCode.BadRequest, invalid.StatusCode);
            StringAssert.Contains(await invalid.Content.ReadAsStringAsync(), "invalid or missing fields");
        }
        var saved = await admin.GetStringAsync("/api/v1/settings");
        using var isolated = await SendAsync(admin, path, HttpMethod.Post, input, adminCsrf);
        Assert.AreEqual(HttpStatusCode.BadRequest, isolated.StatusCode);
        StringAssert.Contains(await isolated.Content.ReadAsStringAsync(), "isolated demo");
        Assert.IsFalse((await isolated.Content.ReadAsStringAsync()).Contains(input.smtp.password));
        Assert.AreEqual(saved, await admin.GetStringAsync("/api/v1/settings"));
    }

    [TestMethod]
    public async Task SettingsNeverReturnCredentialsAndBlankUpdatesPreserveThem()
    {
        var input = new
        {
            syncMinutes = 60,
            minimumPlaySeconds = 120,
            noticeDays = 0,
            applicationUrl = "",
            requireNotices = true,
            aiEnabled = false,
            aiModel = "example-model",
            aiKey = "test-key-never-return",
            smtp = new
            {
                host = "",
                port = 587,
                security = "starttls",
                username = "",
                password = "test-mail-password",
                allowSelfSignedCertificates = true,
                fromAddress = "",
                fromName = "Library"
            }
        };
        var saved = await SendAsync(admin, "/api/v1/settings", HttpMethod.Put, input, adminCsrf);
        Assert.AreEqual(HttpStatusCode.OK, saved.StatusCode);
        var text = await saved.Content.ReadAsStringAsync();
        Assert.IsFalse(text.Contains("test-key-never-return"));
        Assert.IsFalse(text.Contains("test-mail-password"));
        Assert.IsFalse(text.Contains("Ciphertext", StringComparison.OrdinalIgnoreCase));
        var settings = await admin.GetFromJsonAsync<JsonElement>("/api/v1/settings");
        Assert.IsTrue(settings.GetProperty("hasAiKey").GetBoolean());
        Assert.IsTrue(settings.GetProperty("smtp").GetProperty("allowSelfSignedCertificates").GetBoolean());
        var blank = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(settings.GetRawText())!;
        blank["aiKey"] = JsonSerializer.SerializeToElement("");
        var again = await SendAsync(admin, "/api/v1/settings", HttpMethod.Put, blank, adminCsrf);
        Assert.AreEqual(HttpStatusCode.OK, again.StatusCode);
        Assert.IsTrue((await again.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("hasAiKey").GetBoolean());
    }

    [TestMethod]
    public async Task ViewerCannotReadAdminSettingsOtherPeopleOrFilePaths()
    {
        var created = await SendAsync(admin, "/api/v1/accounts/viewer-test", HttpMethod.Put, new
        {
            username = "viewer",
            password = "test-viewer-password-123",
            role = "viewer",
            personId = "demo-alex",
            disabled = false
        }, adminCsrf);
        Assert.AreEqual(HttpStatusCode.OK, created.StatusCode);
        using var viewer = Client();
        var login = await SendAsync(viewer, "/api/v1/auth/login", HttpMethod.Post, new
        {
            username = "viewer",
            password = "test-viewer-password-123"
        }, await CsrfAsync(viewer));
        Assert.AreEqual(HttpStatusCode.OK, login.StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/v1/settings")).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/v1/artwork/cached/" + new string('a', 64))).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/v1/reports/not-a-batch/preview")).StatusCode);
        using (var anonymous = Client())
        {
            Assert.AreEqual(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/artwork/cached/" + new string('a', 64))).StatusCode);
        }
        var discovery = await viewer.GetFromJsonAsync<JsonElement>("/api/v1/tv/discover?view=grouped&pageSize=1");
        var scopeKey = discovery.GetProperty("items")[0].GetProperty("key").GetString();
        var scopeRoute = "/api/v1/tv/" + Uri.EscapeDataString(scopeKey!) + "/scopes/" + Uri.EscapeDataString(scopeKey!);
        var scopedOverview = await viewer.GetFromJsonAsync<JsonElement>(scopeRoute + "/overview");
        Assert.IsFalse(scopedOverview.GetProperty("capabilities").GetProperty("viewers").GetBoolean());
        Assert.AreEqual(0, scopedOverview.GetProperty("item").GetProperty("sources").GetArrayLength());
        foreach (var section in new[] { "viewers", "files", "requesters" })
        {
            using var scopedDenied = await viewer.GetAsync(scopeRoute + "/" + section);
            Assert.AreEqual(HttpStatusCode.Forbidden, scopedDenied.StatusCode);
        }
        using var smtpTest = await SendAsync(viewer, "/api/v1/settings/smtp/test", HttpMethod.Post, new
        {
        }, await CsrfAsync(viewer));
        Assert.AreEqual(HttpStatusCode.Forbidden, smtpTest.StatusCode);
        using var plexSetup = await SendAsync(viewer, "/api/v1/connections/plex/setup", HttpMethod.Post, new
        {
            connectionId = "new-plex"
        }, await CsrfAsync(viewer));
        Assert.AreEqual(HttpStatusCode.Forbidden, plexSetup.StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/v1/sync")).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/v1/sync/runs/example")).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/v1/connections")).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/v1/external-users")).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/v1/library/anything/requesters")).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/v1/people/duplicates")).StatusCode);
        using var unlink = await SendAsync(viewer, "/api/v1/external-users/example/person?personId=demo-alex", HttpMethod.Delete, new
        {
        }, await CsrfAsync(viewer));
        Assert.AreEqual(HttpStatusCode.Forbidden, unlink.StatusCode);
        var people = await viewer.GetFromJsonAsync<JsonElement>("/api/v1/people");
        Assert.AreEqual(1, people.GetProperty("items").GetArrayLength());
        Assert.AreEqual("Alex Morgan", people.GetProperty("items")[0].GetProperty("name").GetString());
        var library = await viewer.GetFromJsonAsync<JsonElement>("/api/v1/library");
        Assert.IsTrue(library.GetProperty("items").EnumerateArray().All(x => x.GetProperty("sources").GetArrayLength() == 0));
        Assert.IsTrue(library.GetProperty("items").EnumerateArray().All(x => x.GetProperty("viewerIds").GetArrayLength() == 0));
        var seriesPage = await viewer.GetFromJsonAsync<JsonElement>("/api/v1/library?kind=series&pageSize=1");
        var series = seriesPage.GetProperty("items")[0];
        var tvRoute = "/api/v1/tv/" + Uri.EscapeDataString(series.GetProperty("key").GetString()!);
        foreach (var suffix in new[] { "/seasons", "/seasons/1/episodes" })
        {
            var hierarchy = await viewer.GetFromJsonAsync<JsonElement>(tvRoute + suffix);
            Assert.IsTrue(hierarchy.GetProperty("items").GetArrayLength() > 0);
            foreach (var node in hierarchy.GetProperty("items").EnumerateArray())
            {
                Assert.AreEqual(0, node.GetProperty("assetKeys").GetArrayLength());
                Assert.AreEqual(0, node.GetProperty("episodeAssets").EnumerateObject().Count());
                Assert.AreEqual(0, node.GetProperty("episodeFingerprints").EnumerateObject().Count());
                Assert.AreEqual("", node.GetProperty("fingerprint").GetString());
                Assert.AreEqual(0, node.GetProperty("item").GetProperty("sources").GetArrayLength());
            }
        }
        Assert.AreEqual(HttpStatusCode.OK, (await viewer.GetAsync(tvRoute + "/seasons/1/history/demo-alex?pageSize=1")).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await viewer.GetAsync(tvRoute + "/seasons/1/history/demo-sam")).StatusCode);
        var dashboard = await viewer.GetFromJsonAsync<JsonElement>("/api/v1/dashboard");
        Assert.AreEqual(0, dashboard.GetProperty("topPeople").GetArrayLength());
        Assert.AreEqual(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/v1/reports/anything/demo-sam/export")).StatusCode);
        var mutation = await SendAsync(viewer, "/api/v1/cleanup/batches", HttpMethod.Post, new
        {
        }, await CsrfAsync(viewer));
        Assert.AreEqual(HttpStatusCode.Forbidden, mutation.StatusCode);

        var directory = await admin.GetFromJsonAsync<JsonElement>("/api/v1/accounts?pageSize=1");
        var directoryText = directory.GetRawText();
        Assert.IsFalse(directoryText.Contains("passwordHash", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(directoryText.Contains("securityStamp", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(directoryText.Contains("concurrencyStamp", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(directory.TryGetProperty("total", out _));
        using var promotion = await SendAsync(admin, "/api/v1/accounts/viewer-test", HttpMethod.Put, new
        {
            username = "viewer",
            role = "admin",
            personId = "demo-alex",
            disabled = false
        }, adminCsrf);
        Assert.AreEqual(HttpStatusCode.OK, promotion.StatusCode);
        var expired = await viewer.GetFromJsonAsync<JsonElement>("/api/v1/auth/session");
        Assert.IsFalse(expired.GetProperty("authenticated").GetBoolean(), "Identity security-stamp validation must reject the old role-bearing cookie.");
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await viewer.GetAsync("/api/v1/accounts")).StatusCode);
        using var disable = await SendAsync(admin, "/api/v1/accounts/viewer-test", HttpMethod.Put, new
        {
            username = "viewer",
            role = "viewer",
            personId = "demo-alex",
            disabled = true
        }, adminCsrf);
        Assert.AreEqual(HttpStatusCode.OK, disable.StatusCode);
    }

    [TestMethod]
    public async Task RequesterApiRequiresAnAdministratorAndReturnsBoundedCredentialFreeEvidence()
    {
        var library = await admin.GetFromJsonAsync<JsonElement>("/api/v1/library?pageSize=100");
        var title = library.GetProperty("items").EnumerateArray().First(item => item.GetProperty("kind").GetString() == "movie");
        var key = title.GetProperty("key").GetString()!;
        var path = "/api/v1/library/" + Uri.EscapeDataString(key) + "/requesters";
        using var anonymous = Client();
        using var denied = await anonymous.GetAsync(path);
        Assert.AreEqual(HttpStatusCode.Unauthorized, denied.StatusCode);
        using var response = await admin.GetAsync(path + "?pageSize=1");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        var report = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.AreEqual(key, report.GetProperty("titleKey").GetString());
        Assert.AreEqual(1, report.GetProperty("requests").GetProperty("pageSize").GetInt32());
        var requests = report.GetProperty("requests").GetProperty("items");
        Assert.AreEqual(1, requests.GetArrayLength());
        Assert.AreEqual("linked", requests[0].GetProperty("identity").GetString());
        Assert.IsFalse(string.IsNullOrWhiteSpace(requests[0].GetProperty("name").GetString()));
        Assert.IsFalse(string.IsNullOrWhiteSpace(requests[0].GetProperty("personId").GetString()));
        Assert.IsTrue(report.GetProperty("sources").GetArrayLength() > 0);
        var json = report.GetRawText();
        foreach (var privateField in new[] { "email", "externalUserId", "secretCiphertext", "baseUrl", "technicalDetails" })
        {
            Assert.IsFalse(json.Contains(privateField, StringComparison.OrdinalIgnoreCase), privateField);
        }
        using var invalid = await admin.GetAsync(path + "?pageSize=101");
        Assert.AreEqual(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var wrongPeriod = await admin.GetAsync(path + "?days=30");
        Assert.AreEqual(HttpStatusCode.BadRequest, wrongPeriod.StatusCode);
        using var missing = await admin.GetAsync("/api/v1/library/missing/requesters");
        Assert.AreEqual(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [TestMethod]
    public async Task AccountDirectoryIsCredentialFreeAndUnlinkRequiresCsrfAndTheCurrentProfile()
    {
        using var anonymous = Client();
        using var denied = await anonymous.GetAsync("/api/v1/external-users");
        Assert.AreEqual(HttpStatusCode.Unauthorized, denied.StatusCode);
        var accounts = await admin.GetFromJsonAsync<JsonElement>("/api/v1/external-users");
        Assert.IsTrue(accounts.GetProperty("items").GetArrayLength() > 0);
        var account = accounts.GetProperty("items")[0];
        Assert.IsTrue(account.TryGetProperty("connectionName", out _));
        Assert.IsTrue(account.TryGetProperty("personName", out _));
        Assert.IsFalse(accounts.GetRawText().Contains("secret", StringComparison.OrdinalIgnoreCase));
        var id = account.GetProperty("id").GetString();
        var personId = account.GetProperty("personId").GetString();
        using var noCsrf = await SendAsync(admin, $"/api/v1/external-users/{id}/person?personId={personId}", HttpMethod.Delete, new
        {
        }, null);
        Assert.AreEqual(HttpStatusCode.BadRequest, noCsrf.StatusCode);
        using var missingProfile = await SendAsync(admin, $"/api/v1/external-users/{id}/person", HttpMethod.Delete, new
        {
        }, adminCsrf);
        Assert.AreEqual(HttpStatusCode.BadRequest, missingProfile.StatusCode);
        using var missingAccount = await SendAsync(admin, $"/api/v1/external-users/missing/person?personId={personId}", HttpMethod.Delete, new
        {
        }, adminCsrf);
        Assert.AreEqual(HttpStatusCode.NotFound, missingAccount.StatusCode);
        using var stale = await SendAsync(admin, $"/api/v1/external-users/{id}/person", HttpMethod.Put, new
        {
            personId,
            previousPersonId = "stale"
        }, adminCsrf);
        Assert.AreEqual(HttpStatusCode.Conflict, stale.StatusCode);
    }

    [TestMethod]
    public async Task DashboardDeduplicatesSharedDemoCatalogAndReportsOnlyPlaybackEvidence()
    {
        var dashboard = await admin.GetFromJsonAsync<JsonElement>("/api/v1/dashboard");
        Assert.AreEqual(30, dashboard.GetProperty("movies").GetInt32());
        Assert.AreEqual(8, dashboard.GetProperty("series").GetInt32());
        Assert.AreEqual(3, dashboard.GetProperty("uniqueViewers").GetInt32());
        Assert.IsFalse(dashboard.TryGetProperty("communities", out _));
        Assert.IsFalse(dashboard.TryGetProperty("reportedPlayback", out _));
        Assert.AreEqual(0, dashboard.GetProperty("nativeHistoryPlays").GetInt32());
        Assert.IsTrue(dashboard.GetProperty("plays").GetInt32() > 0);
    }

    [TestMethod]
    public async Task ActiveTwoMovieNoticePreviewAndExportsAgreeForSelectedRecipient()
    {
        var policy = new CleanupPolicy { IncludeNeverPlayed = true };
        using var preview = await SendAsync(admin, "/api/v1/cleanup/preview?pageSize=96", HttpMethod.Post, policy, adminCsrf);
        preview.EnsureSuccessStatusCode();
        var candidates = await preview.Content.ReadFromJsonAsync<JsonElement>();
        var movies = candidates.GetProperty("items").EnumerateArray().Where(item => item.GetProperty("eligible").GetBoolean() &&
            item.GetProperty("item").GetProperty("kind").GetString() == "movie").Take(2).ToArray();
        Assert.AreEqual(2, movies.Length);
        var keys = movies.Select(item => item.GetProperty("item").GetProperty("key").GetString()).ToArray();
        using var created = await SendAsync(admin, "/api/v1/cleanup/batches", HttpMethod.Post,
            new { name = "Two movie report", policy, itemKeys = keys }, adminCsrf);
        created.EnsureSuccessStatusCode();
        var batchId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        var settings = await admin.GetFromJsonAsync<JsonElement>("/api/v1/settings");
        using var prepared = await SendAsync(admin, $"/api/v1/cleanup/batches/{batchId}/prepare-notices", HttpMethod.Post,
            new { noticeDays = 7, readyEmail = "", requireNotices = settings.GetProperty("requireNotices").GetBoolean(), notifyByEmail = false }, adminCsrf);
        prepared.EnsureSuccessStatusCode();
        if (Environment.GetEnvironmentVariable("LENSARR_NOTICE_LARGE_INVENTORY") == "1")
        {
            await NoticeBrowserInventory.SeedAsync(Path.Combine(dataPath, "demo.db"));
        }
        var reportPage = await admin.GetFromJsonAsync<JsonElement>($"/api/v1/reports/{batchId}/preview");
        var report = reportPage.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("report")).Single(item => item.GetProperty("personId").GetString() == "demo-jordan");
        var planned = report.GetProperty("requested").EnumerateArray().Concat(report.GetProperty("other").EnumerateArray()).ToArray();
        Assert.AreEqual(2, planned.Length);
        var html = await admin.GetStringAsync($"/api/v1/reports/{batchId}/demo-jordan/export");
        var csv = await admin.GetStringAsync($"/api/v1/reports/{batchId}/demo-jordan/export?format=csv");
        foreach (var item in planned)
        {
            var title = item.GetProperty("title").GetString()!;
            StringAssert.Contains(html, System.Net.WebUtility.HtmlEncode(title));
            StringAssert.Contains(csv, title);
        }
        if (Environment.GetEnvironmentVariable("LENSARR_NOTICE_BROWSER") == "1")
        {
            await RunBrowserAsync("tests/browser/removal-notice.cjs", TestContext);
        }
        using var cancelled = await SendAsync(admin, $"/api/v1/cleanup/batches/{batchId}/cancel", HttpMethod.Post, new { }, adminCsrf);
        cancelled.EnsureSuccessStatusCode();
    }

    [TestMethod]
    public async Task ReportExportUsesTheRegisteredMvcRendererAndPreservesCsvDownloads()
    {
        var policy = new CleanupPolicy { IncludeNeverPlayed = true };
        using var previewResponse = await SendAsync(admin, "/api/v1/cleanup/preview", HttpMethod.Post, policy, adminCsrf);
        previewResponse.EnsureSuccessStatusCode();
        var preview = await previewResponse.Content.ReadFromJsonAsync<JsonElement>();
        var key = preview.GetProperty("items").EnumerateArray().First(x => x.GetProperty("eligible").GetBoolean())
            .GetProperty("item").GetProperty("key").GetString()!;
        using var created = await SendAsync(admin, "/api/v1/cleanup/batches", HttpMethod.Post,
            new
            {
                name = "MVC export verification",
                policy,
                itemKeys = new[] { key }
            }, adminCsrf);
        created.EnsureSuccessStatusCode();
        var batchId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        try
        {
            var people = await admin.GetFromJsonAsync<JsonElement>("/api/v1/people");
            var personId = people.GetProperty("items")[0].GetProperty("id").GetString();
            var path = $"/api/v1/reports/{batchId}/{personId}/export";
            using var htmlResponse = await admin.GetAsync(path);
            htmlResponse.EnsureSuccessStatusCode();
            var html = await htmlResponse.Content.ReadAsStringAsync();
            Assert.AreEqual("text/html", htmlResponse.Content.Headers.ContentType!.MediaType);
            Assert.IsTrue(htmlResponse.Content.Headers.ContentDisposition!.ToString().Contains("library-notice.html"));
            Assert.IsTrue(html.Contains("<!doctype html>", StringComparison.OrdinalIgnoreCase));
            Assert.IsTrue(html.Contains("<h2>Related to your requests</h2>"));
            Assert.IsTrue(html.Contains("<h2>Other planned items</h2>"));

            using var csvResponse = await admin.GetAsync(path + "?format=csv");
            csvResponse.EnsureSuccessStatusCode();
            Assert.AreEqual("text/csv", csvResponse.Content.Headers.ContentType!.MediaType);
            Assert.IsTrue(csvResponse.Content.Headers.ContentDisposition!.ToString().Contains("library-notice.csv"));
            Assert.IsTrue((await csvResponse.Content.ReadAsStringAsync()).StartsWith("Section,Title,Reason,Estimated bytes,Request context"));
        }
        finally
        {
            using var cancelled = await SendAsync(admin, $"/api/v1/cleanup/batches/{batchId}/cancel", HttpMethod.Post, new
            {
            }, adminCsrf);
            cancelled.EnsureSuccessStatusCode();
        }
    }

    [TestMethod]
    public async Task QueuedSyncRunsAfterRequestScopeEnds()
    {
        var response = await SendAsync(admin, "/api/v1/sync", HttpMethod.Post, new
        {
        }, adminCsrf);
        Assert.AreEqual(HttpStatusCode.Accepted, response.StatusCode);
        await Task.Delay(2200);
        var status = await admin.GetFromJsonAsync<JsonElement>("/api/v1/status");
        Assert.AreEqual(JsonValueKind.Null, status.GetProperty("error").ValueKind);
    }

    [TestMethod]
    public async Task SyncHistoryUsesConfiguredRetentionFiltersAndCredentialFreeDetails()
    {
        var overview = await admin.GetFromJsonAsync<JsonElement>("/api/v1/sync?connectionId=demo-plex&pageSize=1");
        Assert.AreEqual(7, overview.GetProperty("retentionDays").GetInt32(), "Environment configuration must override the default retention.");
        var history = overview.GetProperty("history");
        Assert.AreEqual(1, history.GetProperty("items").GetArrayLength());
        Assert.IsFalse(history.GetProperty("hasMore").GetBoolean());
        var summary = history.GetProperty("items").EnumerateArray().Single();
        Assert.AreEqual(0, summary.GetProperty("titles").GetArrayLength());
        var detail = await admin.GetFromJsonAsync<JsonElement>("/api/v1/sync/runs/" + summary.GetProperty("id").GetString());
        Assert.AreEqual("succeeded", detail.GetProperty("status").GetString());
        Assert.AreEqual(30, detail.GetProperty("counts").GetProperty("movies").GetInt32());
        Assert.AreEqual(38, detail.GetProperty("titles").GetArrayLength());
        Assert.AreEqual(3, detail.GetProperty("people").GetArrayLength());
        Assert.IsFalse(detail.EnumerateObject().Any(property => property.Name.Contains("secret", StringComparison.OrdinalIgnoreCase)));
        Assert.IsFalse(detail.GetRawText().Contains("/movies/", StringComparison.Ordinal));
        var failed = await admin.GetFromJsonAsync<JsonElement>("/api/v1/sync?connectionId=demo-seerr&status=failed");
        Assert.AreEqual(1, failed.GetProperty("history").GetProperty("items").GetArrayLength());
        var failedSummary = failed.GetProperty("history").GetProperty("items")[0];
        Assert.AreEqual(JsonValueKind.Null, failedSummary.GetProperty("technicalDetails").ValueKind);
        var failureDetail = await admin.GetFromJsonAsync<JsonElement>("/api/v1/sync/runs/" + failedSummary.GetProperty("id").GetString());
        StringAssert.Contains(failureDetail.GetProperty("technicalDetails").GetString()!, "HTTP status: 401");
        foreach (var query in new[] { "cursor=invalid", "pageSize=101", "status=unknown" })
        {
            using var invalid = await admin.GetAsync("/api/v1/sync?" + query);
            Assert.AreEqual(HttpStatusCode.BadRequest, invalid.StatusCode);
        }
        using var noCsrf = await SendAsync(admin, "/api/v1/sync/demo-plex", HttpMethod.Post, new
        {
        }, null);
        Assert.AreEqual(HttpStatusCode.BadRequest, noCsrf.StatusCode);
        using var missing = await SendAsync(admin, "/api/v1/sync/missing-connection", HttpMethod.Post, new
        {
        }, adminCsrf);
        Assert.AreEqual(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [TestMethod]
    public async Task BrowserWorkflows()
    {
        if (Environment.GetEnvironmentVariable("LENSARR_BROWSER_TESTS") != "1" && TestContext.Properties["BrowserTests"]?.ToString() != "true")
        {
            Assert.Inconclusive("Opt in using --settings tests/browser.runsettings after building the frontend.");
        }
        await RunBrowserAsync("tests/browser/smoke.cjs", TestContext, TimeSpan.FromMinutes(5));
    }

    [TestMethod]
    public async Task TvScopeBrowser()
    {
        if (Environment.GetEnvironmentVariable("LENSARR_BROWSER_TESTS") != "1" && TestContext.Properties["BrowserTests"]?.ToString() != "true")
        {
            Assert.Inconclusive("Opt-in browser regression.");
        }
        await RunBrowserAsync("tests/browser/tv-smoke.cjs", TestContext);
    }

    [TestMethod]
    public async Task PeopleExperienceBrowser()
    {
        if (Environment.GetEnvironmentVariable("LENSARR_BROWSER_TESTS") != "1" && TestContext.Properties["BrowserTests"]?.ToString() != "true")
        {
            Assert.Inconclusive("Opt in using --settings tests/browser.runsettings after building the frontend.");
        }
        await RunBrowserAsync("tests/browser/people-smoke.cjs", TestContext);
    }

    [TestMethod]
    public async Task PeopleBrowseRoutesValidateControlsAndExposePagedResults()
    {
        var result = await admin.GetFromJsonAsync<JsonElement>("/api/v1/people/browse?sort=hours&pageSize=1");
        Assert.AreEqual(1, result.GetProperty("items").GetArrayLength());
        Assert.AreEqual(1, result.GetProperty("pageSize").GetInt32());
        Assert.IsTrue(result.GetProperty("hasMore").GetBoolean());
        Assert.IsFalse(result.TryGetProperty("total", out _));
        foreach (var query in new[] { "cursor=invalid", "pageSize=101", "platform=999", "sort=invalid", "days=0", "search=" + new string('x', 301) })
        {
            using var response = await admin.GetAsync("/api/v1/people/browse?" + query);
            Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode, query);
        }
    }

    [TestMethod]
    public async Task DuplicateProfileRoutesUseBoundedAdminQueriesAndValidateReviewedChanges()
    {
        var result = await admin.GetFromJsonAsync<JsonElement>("/api/v1/people/duplicates?pageSize=12");
        Assert.AreEqual(12, result.GetProperty("pageSize").GetInt32());
        Assert.IsFalse(result.TryGetProperty("total", out _));
        foreach (var query in new[] { "cursor=invalid", "pageSize=101", "search=" + new string('x', 301) })
        {
            using var response = await admin.GetAsync("/api/v1/people/duplicates?" + query);
            Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode, query);
        }
        using var csrf = await SendAsync(admin, "/api/v1/people/duplicates/demo-alex/keep-separate", HttpMethod.Post,
            new { targetPersonId = "demo-sam", email = "alex@example.test" }, null);
        Assert.AreEqual(HttpStatusCode.BadRequest, csrf.StatusCode);
        using var stale = await SendAsync(admin, "/api/v1/people/duplicates/demo-alex/keep-separate", HttpMethod.Post,
            new { targetPersonId = "demo-sam", email = "alex@example.test" }, adminCsrf);
        Assert.AreEqual(HttpStatusCode.Conflict, stale.StatusCode);
        using var missing = await SendAsync(admin, "/api/v1/people/duplicates/demo-alex/keep-separate", HttpMethod.Post,
            new { targetPersonId = "demo-sam" }, adminCsrf);
        Assert.AreEqual(HttpStatusCode.BadRequest, missing.StatusCode);
        using var empty = await SendAsync(admin, "/api/v1/people/duplicates/demo-alex/keep-separate", HttpMethod.Post,
            new { targetPersonId = "", email = "same@example.test" }, adminCsrf);
        Assert.AreEqual(HttpStatusCode.BadRequest, empty.StatusCode);
        using var emptyTarget = await SendAsync(admin, "/api/v1/people/demo-alex/merge", HttpMethod.Post,
            new { targetPersonId = "" }, adminCsrf);
        Assert.AreEqual(HttpStatusCode.BadRequest, emptyTarget.StatusCode);
    }

    [TestMethod]
    public async Task UsernameDuplicateRoutesRevalidateEvidenceAndPersistDismissalsAndReviewedMerges()
    {
        using var store = new SqliteReportingStore(Path.Combine(dataPath, "demo.db"));
        await store.WriteManyAsync([new Person { Id = "username-route-first", Name = "routeviewer" },
            new Person { Id = "username-route-second", Name = "routeviewr" }]);
        try
        {
            var result = await admin.GetFromJsonAsync<JsonElement>("/api/v1/people/duplicates?search=routeview");
            var suggestion = result.GetProperty("items").EnumerateArray().Single();
            var username = suggestion.GetProperty("username");
            Assert.IsFalse(username.GetProperty("exact").GetBoolean());
            var firstId = suggestion.GetProperty("first").GetProperty("id").GetString()!;
            var secondId = suggestion.GetProperty("second").GetProperty("id").GetString()!;
            using var invalid = await SendAsync(admin, "/api/v1/people/duplicates/" + firstId + "/keep-separate", HttpMethod.Post,
                new { targetPersonId = secondId, username = new { first = "", second = "routeviewer", exact = false } }, adminCsrf);
            Assert.AreEqual(HttpStatusCode.BadRequest, invalid.StatusCode);
            using var stale = await SendAsync(admin, "/api/v1/people/" + firstId + "/merge", HttpMethod.Post,
                new { targetPersonId = secondId, matchingUsername = new { first = "changedviewer", second = "routeviewer", exact = false } }, adminCsrf);
            Assert.AreEqual(HttpStatusCode.Conflict, stale.StatusCode);
            using var dismissed = await SendAsync(admin, "/api/v1/people/duplicates/" + firstId + "/keep-separate", HttpMethod.Post,
                new { targetPersonId = secondId, username }, adminCsrf);
            Assert.AreEqual(HttpStatusCode.OK, dismissed.StatusCode, await dismissed.Content.ReadAsStringAsync());
            var remaining = await admin.GetFromJsonAsync<JsonElement>("/api/v1/people/duplicates?search=routeview");
            Assert.AreEqual(0, remaining.GetProperty("items").GetArrayLength());
            Assert.IsNull((await store.ReadAsync<Person>(firstId))!.MergedIntoId);
            using var merged = await SendAsync(admin, "/api/v1/people/" + firstId + "/merge", HttpMethod.Post,
                new { targetPersonId = secondId, matchingUsername = username }, adminCsrf);
            Assert.AreEqual(HttpStatusCode.OK, merged.StatusCode, await merged.Content.ReadAsStringAsync());
            Assert.AreEqual(secondId, (await store.ReadAsync<Person>(firstId))!.MergedIntoId);
        }
        finally
        {
            await store.CommitAsync([new StoredChange(nameof(Person), "username-route-first", null),
                new StoredChange(nameof(Person), "username-route-second", null)]);
        }
    }

    [TestMethod]
    public async Task ConsistentListingsBrowser()
    {
        if (Environment.GetEnvironmentVariable("LENSARR_BROWSER_TESTS") != "1" && TestContext.Properties["BrowserTests"]?.ToString() != "true")
        {
            Assert.Inconclusive("Enable the published-host browser checks to verify shared pagination.");
        }
        await RunBrowserAsync("tests/browser/listings.cjs", TestContext);
    }

    private static async Task RunBrowserAsync(string script, TestContext context, TimeSpan? timeout = null)
    {
        var start = new ProcessStartInfo("node") { WorkingDirectory = repository, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(script);
        start.Environment["LENSARR_TEST_URL"] = baseUrl;
        start.Environment["LENSARR_TEST_PASSWORD"] = AdminPassword;
        start.Environment["LENSARR_TEST_COOKIES"] = JsonSerializer.Serialize(adminCookies.GetCookies(new Uri(baseUrl)).Cast<Cookie>()
            .Select(cookie => new { name = cookie.Name, value = cookie.Value, url = baseUrl, httpOnly = cookie.HttpOnly, secure = cookie.Secure }));
        using var browser = Process.Start(start)!;
        var stdout = browser.StandardOutput.ReadToEndAsync();
        var stderr = browser.StandardError.ReadToEndAsync();
        try
        {
            await browser.WaitForExitAsync().WaitAsync(timeout ?? TimeSpan.FromSeconds(120));
        }
        catch (TimeoutException)
        {
            if (!browser.HasExited)
            {
                browser.Kill(entireProcessTree: true);
            }
            await browser.WaitForExitAsync();
            context.WriteLine(await stdout);
            context.WriteLine(await stderr);
            throw;
        }
        context.WriteLine(await stdout);
        context.WriteLine(await stderr);
        Assert.AreEqual(0, browser.ExitCode, await stderr);
    }

    public TestContext TestContext { get; set; } = null!;

    [ClassCleanup]
    public static async Task StopAsync()
    {
        admin?.Dispose();
        if (server is not null)
        {
            if (!server.HasExited)
            {
                server.Kill(entireProcessTree: true);
            }
            await server.WaitForExitAsync();
            server.Dispose();
        }
        if (Directory.Exists(temporaryPath))
        {
            Directory.Delete(temporaryPath, true);
        }
    }
}
