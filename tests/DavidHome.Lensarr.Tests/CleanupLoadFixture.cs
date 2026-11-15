using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

internal static class CleanupLoadFixture
{
    private static readonly string DirectoryPath = Path.Combine(Path.GetTempPath(), "lensarr-cleanup-load-" + Guid.NewGuid().ToString("N"));
    private static readonly Lazy<Task<string>> Database = new(CreateDatabaseAsync);

    internal static DateTimeOffset? SyntheticHealthRenewedAt { get; private set; }

    internal static Task<string> DatabaseAsync() => Database.Value;

    internal static void DeleteDatabase()
    {
        if (Directory.Exists(DirectoryPath))
        {
            Directory.Delete(DirectoryPath, recursive: true);
        }
    }

    private static async Task<string> CreateDatabaseAsync()
    {
        var supplied = Environment.GetEnvironmentVariable("LENSARR_CLEANUP_LOAD_DATABASE");
        Directory.CreateDirectory(DirectoryPath);
        var path = Path.Combine(DirectoryPath, "reporting.db");
        if (!string.IsNullOrWhiteSpace(supplied))
        {
            Assert.IsTrue(File.Exists(supplied), "The supplied synthetic benchmark database must exist.");
            await using (var source = new SqliteConnection("Data Source=" + supplied + ";Mode=ReadOnly;Pooling=False"))
            {
                await using var destination = new SqliteConnection("Data Source=" + path);
                await source.OpenAsync();
                await destination.OpenAsync();
                source.BackupDatabase(destination);
            }
            using var cached = new SqliteReportingStore(path);
            var server = await cached.ReadAsync<Connection>("jf");
            Assert.AreEqual("http://synthetic.invalid", server!.BaseUrl);
            Assert.AreEqual("synthetic-server", server.ServerIdentity);
            SyntheticHealthRenewedAt = DateTimeOffset.UtcNow;
            await cached.WriteAsync(server with { LastSuccessfulSync = SyntheticHealthRenewedAt });
            return path;
        }
        using var store = new SqliteReportingStore(path);
        await store.InitializeAsync();
        await SeedAsync(store, DateTimeOffset.UtcNow);
        return path;
    }

    internal static async Task SeedAsync(SqliteReportingStore store, DateTimeOffset now)
    {
        var connection = new Connection
        {
            Id = "jf",
            Name = "Synthetic Jellyfin",
            Kind = ProviderKind.Jellyfin,
            Enabled = true,
            BaseUrl = "http://synthetic.invalid",
            ServerIdentity = "synthetic-server",
            DeletionEnabled = true,
            LastSuccessfulSync = now,
            HistoryReliableSince = now.AddYears(-5),
            StorageRoots = [new("/movies", "media")]
        };
        SourceItem Source(string id, MediaKind kind, int number) => new()
        {
            Id = Identity.For("jf", id),
            ConnectionId = "jf",
            ExternalId = id,
            Kind = kind,
            Title = "Catalog " + number.ToString("D4"),
            LibraryId = kind == MediaKind.Movie ? "movies" : "tv",
            LibraryName = "Synthetic",
            SourceAddedAt = now.AddYears(-3),
            FirstObservedAt = now.AddYears(-2),
            LastObservedAt = now,
            ItemDeletionVerified = true,
            ProviderIds = new() { [kind == MediaKind.Movie ? "tmdb" : "tvdb"] = id },
            Files = kind == MediaKind.Series ? [] : [new("/movies/" + id + ".mkv", 1_000_000_000)]
        };
        var movies = Enumerable.Range(0, 720).Select(index => Source("movie-" + index, MediaKind.Movie, index)).ToArray();
        var parents = Enumerable.Range(0, 152).Select(index => Source("show-" + index, MediaKind.Series, index * 6)).ToArray();
        var episodes = parents.SelectMany((parent, index) => Enumerable.Range(0, index == 0 ? 500 : 20 + (index <= 70 ? 1 : 0))
            .Select(number => Source(parent.ExternalId + "-episode-" + number, MediaKind.Episode, number) with
            {
                SeriesExternalId = parent.ExternalId,
                SeriesTitle = parent.Title,
                SeasonNumber = index % 19 == 5 && number == 0 ? null : number / 25,
                EpisodeNumber = index % 19 == 5 && number == 0 ? null : number % 25 + 1,
                ItemDeletionVerified = !(index % 19 == 5 && number == 0),
                Files = [new("/movies/" + parent.ExternalId + "/" + (index % 13 == 4 && number == 1 ? 0 : number) + ".mkv", 1_000_000_000)]
            })).ToArray();
        var roots = movies.Concat(parents).ToArray();
        var sources = roots.Concat(episodes).ToArray();
        var counterItems = sources.Select(item => item.ExternalId).Concat(Enumerable.Range(0, 36).Select(index => "unmapped-" + index)).ToArray();
        var people = Enumerable.Range(0, 9).Select(index => new Person { Id = "person-" + index, Name = "Synthetic viewer " + index }).ToArray();
        var users = people.Select((person, index) => new ExternalUser
        {
            Id = "account-" + index,
            ConnectionId = "jf",
            ExternalId = "viewer-" + index,
            Name = person.Name,
            PersonId = person.Id
        }).ToArray();
        var cohorts = sources.ToDictionary(item => item.ExternalId, item => int.Parse(item.ExternalId.Split('-')[1]));
        var counters = counterItems.SelectMany((item, index) => users.Select(user => new UsageCounter
        {
            Id = Identity.For("counter", item, user.ExternalId),
            ConnectionId = "jf",
            ExternalItemId = item,
            ExternalUserId = user.ExternalId,
            PlayCount = cohorts.GetValueOrDefault(item, index) % 11 == 0 ? 0 : 2,
            LastPlayedAt = cohorts.GetValueOrDefault(item, index) % 11 == 0 ? null : now.AddDays(cohorts.GetValueOrDefault(item, index) % 7 == 0 ? -5 : -800),
            ObservedAt = now
        })).ToArray();
        Assert.AreEqual(3590, episodes.Length);
        Assert.AreEqual(40482, counters.Length);
        await store.CommitAsync(new[] { ModelJson.Change(connection), ModelJson.Change(new AppSettings()) }
            .Concat(sources.Select(ModelJson.Change)).Concat(roots.Select(root => ModelJson.Change(new ContentIdentity
            {
                Id = "title-" + root.ExternalId,
                Kind = root.Kind,
                SourceItemIds = [root.Id]
            })))
            .Concat(people.Select(ModelJson.Change)).Concat(users.Select(ModelJson.Change)).Concat(counters.Select(ModelJson.Change))
            .Concat(roots.Where((_, index) => index % 10 == 3).Select(root => ModelJson.Change(new Protection
            {
                Id = "preserve-" + root.ExternalId,
                Name = "Synthetic preservation",
                ItemKey = "title-" + root.ExternalId
            }))));
    }
}
