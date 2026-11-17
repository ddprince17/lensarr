using System.Diagnostics;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
[DoNotParallelize]
public sealed class LibraryAccessBrowserTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task LibraryAccessUsesRealApiAcrossDesktopAndMobile()
    {
        if (Environment.GetEnvironmentVariable("LENSARR_BROWSER_TESTS") != "1" && TestContext.Properties["BrowserTests"]?.ToString() != "true")
        {
            Assert.Inconclusive("Opt in with tests/browser.runsettings after building frontend assets.");
        }
        await using var app = new StartupApplicationFixture { RunBackgroundOperations = false };
        await app.SeedAsync(async store =>
        {
            await LibraryAccessHttpTests.SeedAsync(store);
            var owner = (await store.ReadAsync<ExternalUser>("plex-account"))!;
            await store.WriteAsync(owner with { ExternalId = "1", ProviderAccountId = "42" });
            var ownerAccess = (await store.ReadAsync<AccountLibraryAccess>("plex-account"))!;
            await store.WriteAsync(ownerAccess with { ExternalId = "1" });
            foreach (var kind in new[] { ProviderKind.Seerr, ProviderKind.Tautulli })
            {
                var id = kind.ToString();
                await store.WriteAsync(new Connection { Id = id, Name = id, Kind = kind, Enabled = true });
                await store.WriteAsync(new ExternalUser { Id = id + "-account", ConnectionId = id, ExternalId = "7", PersonId = "person", Name = "Viewer" });
            }

            var now = DateTimeOffset.UtcNow;
            var plex = (await store.ReadAsync<Connection>("plex"))!;
            await store.WriteAsync(plex with { LastSuccessfulSync = now });
            await store.WriteAsync(new Connection { Id = "blocked", Name = "Restricted Plex", Kind = ProviderKind.Plex, ServerIdentity = "blocked", Enabled = true });
            await store.WriteAsync(new LibraryCatalog { Id = "blocked", ServerIdentity = "blocked", Libraries = [new("movies", "Restricted Movies", "movie")] });
            await store.WriteAsync(new Person { Id = "mixed", Name = "Unknown Viewer", ReportEnabled = true, LibraryAccess = new(), LibraryAccessConfirmed = true, AllowedLibraryIds = ["jf:movies"], LibraryGrants = [new("jf:movies", now.AddHours(24))] });
            await store.WriteManyAsync(new[] { "plex", "jf", "blocked" }.Select(id => new ExternalUser { Id = "mixed-" + id, ConnectionId = id, ExternalId = "8", PersonId = "mixed", Name = "Viewer" }));
            await store.WriteManyAsync(new[]
            {
                new AccountLibraryAccess { Id = "mixed-plex", ConnectionId = "plex", ExternalId = "8", ServerIdentity = "plex", Status = LibraryAccessStatus.Unknown, Reason = LibraryAccessReason.IncompletePolicy, ObservedAt = now,
                    Diagnostic = new("plexShare", LibraryAccessDiagnosticCode.ConflictingValue, ["allLibraries"]) },
                new AccountLibraryAccess { Id = "mixed-jf", ConnectionId = "jf", ExternalId = "8", ServerIdentity = "jf", Status = LibraryAccessStatus.Verified, Reason = LibraryAccessReason.None, LibraryIds = ["movies"], VerifiedAt = now, ObservedAt = now },
                new AccountLibraryAccess { Id = "mixed-blocked", ConnectionId = "blocked", ExternalId = "8", ServerIdentity = "blocked", Status = LibraryAccessStatus.Denied, Reason = LibraryAccessReason.AccountDisabled, ObservedAt = now }
            });
            var sharedConnections = new List<Connection>();
            foreach (var id in new[] { "plex", "jf" })
            {
                var connection = (await store.ReadAsync<Connection>(id))!;
                sharedConnections.Add(connection with { SharedMediaGroupId = "reviewed-notice-assets" });
            }
            await store.WriteManyAsync(sharedConnections);
            await store.WriteAsync(new AppSettings { RequireNotices = true, ApplicationUrl = "https://notice.example.test", Smtp = new() { Host = "synthetic-no-network" } });
            await store.WriteAsync(new Person
            {
                Id = "notice-human",
                LibraryAccessInvalidatedAt = now.AddMinutes(-5),
                Name = "Notice recipient",
                Email = "notice@example.test",
                ReportEnabled = true,
                LibraryAccessConfirmed = true,
                AllowedLibraryIds = ["jf:movies"],
                LibraryAccess = new() { Mode = LibraryAccessMode.Automatic },
                LibraryGrants = [new("jf:movies", now.AddHours(24))]
            });
            await store.WriteAsync(new ExternalUser { Id = "notice-human-account", ConnectionId = "jf", ExternalId = "9", PersonId = "notice-human", Name = "Notice recipient" });
            var selected = new SourceItem { Id = "notice-plex", ConnectionId = "plex", ExternalId = "notice-plex", LibraryId = "movies", Kind = MediaKind.Movie, Title = "Shared feature", Files = [new("/plex/shared-feature.mkv", 100)] };
            var copy = selected with { Id = "notice-jf", ConnectionId = "jf", ExternalId = "notice-jf", Files = [new("/jf/shared-feature.mkv", 100)] };
            await store.WriteManyAsync(new[] { selected, copy });
            await store.WriteAsync(new ContentIdentity { Id = "notice-feature", Kind = MediaKind.Movie, SourceItemIds = [selected.Id, copy.Id], CreatedAt = now });
            var title = new CatalogTitle { Key = "notice-feature", Kind = MediaKind.Movie, Title = "Shared feature", Sources = [selected, copy], Leaves = [selected, copy], LibraryIds = ["plex:movies", "jf:movies"] };
            var frozen = CleanupScopes.Build(title, [selected], [selected], sharedConnections.ToArray(), CleanupScopeKind.WholeTitle, null, null);
            await store.WriteAsync(new CleanupBatch
            {
                Id = "shared-impact-plan",
                Name = "Shared impact preview",
                Revision = 1,
                Status = BatchStatus.Notices,
                NoticesStartedAt = now.AddMinutes(-10),
                NoticeDays = 7,
                NoticeRecipientIds = ["mixed", "notice-human"],
                Targets = [new() { ItemKey = title.Key, Title = title.Title, SourceItemIds = [selected.Id], LibraryIds = ["plex:movies"], Fingerprint = frozen.Fingerprint, AssetKeys = frozen.AssetKeys }]
            });
        });
        await MediaHistoryHttpTests.StartAsync(app);
        await MediaHistoryHttpTests.SignInAsync(app, "access-browser", null, true);
        var repository = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(repository, "DavidHome.Lensarr.sln")))
        {
            repository = Directory.GetParent(repository)!.FullName;
        }
        var start = new ProcessStartInfo("node")
        {
            WorkingDirectory = repository,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add("tests/browser/library-access.cjs");
        start.Environment["LENSARR_TEST_URL"] = app.Client.BaseAddress!.ToString().TrimEnd('/');
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(90));
        TestContext.WriteLine(await output);
        TestContext.WriteLine(await error);
        Assert.AreEqual(0, process.ExitCode, await error);
        Assert.AreEqual(0, app.Sender.Calls);
    }
}
