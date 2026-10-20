using DavidHome.MediaLibrary.Reporting.Contracts;
using DavidHome.MediaLibrary.Reporting.Core;
using DavidHome.MediaLibrary.Reporting.Models;

namespace DavidHome.MediaLibrary.Reporting.Operations;

/// <summary>Initializes an isolated simulated library without production provider calls.</summary>
public static class DemoData
{
    /// <summary>Seeds simulated catalog and community data only in the isolated demo database.</summary>
    /// <param name="services">The application&apos;s dependency-injection service collection or service provider.</param>
    /// <returns>A task that completes when the operation finishes.</returns>
    public static async Task InitializeAsync(IServiceProvider services)
    {
        var store = services.GetRequiredService<IReportingStore>();
        if ((await store.ReadAllAsync<SourceItem>()).Length > 0)
        {
            // Keep demo health current so old seed timestamps do not block demonstrations.
            foreach (var c in await store.ReadAllAsync<Connection>())
            {
                c.LastSuccessfulSync = DateTimeOffset.UtcNow;
                await store.WriteAsync(c);
            }
            return;
        }
        var now = DateTimeOffset.UtcNow;
        var connections = new[]
        {
            new Connection { Id = "demo-plex", Kind = ProviderKind.Plex, Name = "Plex · Home", BaseUrl = "http://plex:32400", ServerIdentity = "demo-pms",
                DeletionEnabled = true, StorageRoots = [new("/movies", "nas-movies"), new("/tv", "nas-tv")], HistoryReliableSince = now.AddYears(-5) },
            new Connection { Id = "demo-jellyfin", Kind = ProviderKind.Jellyfin, Name = "Jellyfin · Home", BaseUrl = "http://jellyfin:8096", ServerIdentity = "demo-jf",
                DeletionEnabled = true, StorageRoots = [new("/media/movies", "nas-movies"), new("/media/tv", "nas-tv")], HistoryReliableSince = now.AddYears(-5) },
            new Connection { Id = "demo-tautulli", Kind = ProviderKind.Tautulli, Name = "Tautulli", BaseUrl = "http://tautulli:8181", MediaServerConnectionId = "demo-plex",
                DetailedHistoryFrom = now.AddYears(-5), HistoryReliableSince = now.AddYears(-5) },
            new Connection { Id = "demo-seerr", Kind = ProviderKind.Seerr, Name = "Seerr", BaseUrl = "http://seerr:5055", MediaServerConnectionId = "demo-plex" },
            new Connection { Id = "demo-wizarr", Kind = ProviderKind.Wizarr, Name = "Wizarr", BaseUrl = "http://wizarr:5690" }
        };
        foreach (var c in connections)
        {
            c.LastSuccessfulSync = now;
            c.LastAttempt = now;
            c.Version = "Demo";
        }
        await store.WriteManyAsync(connections);
        await store.WriteAsync(new AppSettings { NoticeDays = 0, RequireNotices = true });
        var people = new[]
        {
            new Person { Id = "demo-alex", Name = "Alex Morgan", Email = "alex@example.test", ReportEnabled = true, LibraryAccessConfirmed = true, AllowedLibraryIds = ["*"] },
            new Person { Id = "demo-sam", Name = "Sam Chen", Email = "sam@example.test", ReportEnabled = true, LibraryAccessConfirmed = true, AllowedLibraryIds = ["*"] },
            new Person { Id = "demo-jordan", Name = "Jordan Lee", Email = "jordan@example.test", ReportEnabled = true, LibraryAccessConfirmed = true, AllowedLibraryIds = ["*"] }
        };
        await store.WriteManyAsync(people);
        foreach (var c in connections)
        {
            await store.WriteManyAsync(people.Select((p, index) => new ExternalUser
            {
                Id = Identity.For(c.Id, (index + 1).ToString()),
                ConnectionId = c.Id,
                ExternalId = (index + 1).ToString(),
                PersonId = p.Id,
                Name = p.Name,
                Email = p.Email,
                JoinedAt = c.Kind == ProviderKind.Wizarr ? now.AddDays(-180 - index * 75) : null,
                ExpiresAt = c.Kind == ProviderKind.Wizarr && index == 2 ? now.AddDays(14) : null,
                MembershipStatus = c.Kind == ProviderKind.Wizarr ? "active" : null
            }));
        }
        var movieNames = new[] { "Interstellar", "Arrival", "Dune: Part Two", "The Grand Budapest Hotel", "Spider-Man: Into the Spider-Verse", "The Martian",
            "Everything Everywhere All at Once", "Blade Runner 2049", "Parasite", "The Iron Giant", "Knives Out", "The Social Network",
            "Moon", "The Secret Life of Walter Mitty", "The Prestige", "Whiplash", "WALL·E", "Paddington 2", "Fantastic Mr. Fox", "The Truman Show",
            "The Lighthouse", "Ad Astra", "Oblivion", "The Artist", "Source Code", "The Fall", "Hugo", "The Nice Guys", "Coraline", "Kubo and the Two Strings" };
        var seriesNames = new[] { "Severance", "The Bear", "Andor", "Bluey", "Slow Horses", "Station Eleven", "Dark", "The Expanse" };
        var items = new List<SourceItem>();
        for (var index = 0; index < movieNames.Length + seriesNames.Length; index++)
        {
            var isMovie = index < movieNames.Length;
            var title = isMovie ? movieNames[index] : seriesNames[index - movieNames.Length];
            var family = index is 4 or 9 or 16 or 17 or 18 or 26 or 28 or 29 or 33;
            foreach (var c in connections.Take(2))
            {
                var external = (1000 + index).ToString();
                var folder = (isMovie ? c.StorageRoots[0] : c.StorageRoots[1]).Prefix;
                var root = new SourceItem
                {
                    Id = Identity.For(c.Id, external),
                    ConnectionId = c.Id,
                    ExternalId = external,
                    LibraryId = isMovie ? "movies" : "series",
                    LibraryName = isMovie ? "Movies" : "TV Shows",
                    Kind = isMovie ? MediaKind.Movie : MediaKind.Series,
                    Title = title,
                    Year = 2014 + index % 11,
                    ProviderIds = new() { ["tmdb"] = (10000 + index).ToString(), ["tvdb"] = (20000 + index).ToString() },
                    Genres = family ? ["Animation", "Family"] : index % 3 == 0 ? ["Science Fiction", "Drama"] : ["Drama", "Thriller"],
                    ContentRating = family ? "PG" : "R",
                    Tags = family ? ["Kids"] : [],
                    SourceAddedAt = index == 2 ? now.AddDays(-15) : now.AddDays(-750 - index),
                    FirstObservedAt = now.AddDays(-700),
                    LastObservedAt = now,
                    RuntimeSeconds = isMovie ? 7200 : null,
                    Files = isMovie ? [new(folder + "/" + external + "/movie.mkv", (index + 2) * 1_073_741_824L)] : []
                };
                items.Add(root);
                if (!isMovie)
                {
                    for (var episode = 1; episode <= 8; episode++)
                    {
                        var id = external + "-" + episode;
                        items.Add(new SourceItem
                        {
                            Id = Identity.For(c.Id, id),
                            ConnectionId = c.Id,
                            ExternalId = id,
                            LibraryId = "series",
                            LibraryName = "TV Shows",
                            Kind = MediaKind.Episode,
                            Title = "Episode " + episode,
                            SeriesExternalId = external,
                            SeriesTitle = title,
                            SeasonNumber = 1,
                            EpisodeNumber = episode,
                            SourceAddedAt = root.SourceAddedAt,
                            FirstObservedAt = root.FirstObservedAt,
                            LastObservedAt = now,
                            Files = [new(folder + "/" + external + "/S01E" + episode.ToString("00") + ".mkv", 1_073_741_824)],
                            RuntimeSeconds = 2700
                        });
                    }
                }
            }
            var count = index < 12 ? 25 - index : index < 20 ? 3 : index % 4 == 0 ? 0 : 1;
            for (var play = 0; play < count; play++)
            {
                var started = index < 20 ? now.AddDays(-play * 2 - index % 5).AddHours(-play % 3) : now.AddDays(-480 - index);
                var mediaId = isMovie ? (1000 + index).ToString() : (1000 + index) + "-" + (play % 8 + 1);
                var user = (play % 3 + 1).ToString();
                var eventId = index + "-" + play;
                await store.WriteAsync(new PlayEvent
                {
                    Id = Identity.For("demo-tautulli", eventId),
                    ConnectionId = "demo-tautulli",
                    MediaServerConnectionId = "demo-plex",
                    ExternalItemId = mediaId,
                    ExternalUserId = user,
                    ExternalEventId = eventId,
                    SessionGroupId = eventId,
                    StartedAt = started,
                    EndedAt = started.AddSeconds(isMovie ? 7000 : 2600),
                    ActiveSeconds = isMovie ? 6900 : 2500,
                    ProgressPercent = 96,
                    Evidence = EvidenceKind.DetailedSession
                });
                await store.WriteAsync(new PlayEvent
                {
                    Id = Identity.For("demo-plex", eventId),
                    ConnectionId = "demo-plex",
                    MediaServerConnectionId = "demo-plex",
                    ExternalItemId = mediaId,
                    ExternalUserId = user,
                    ExternalEventId = eventId,
                    StartedAt = started,
                    Evidence = EvidenceKind.NativeHistory
                });
            }
            await store.WriteAsync(new MediaRequest
            {
                Id = Identity.For("demo-seerr", index.ToString()),
                ConnectionId = "demo-seerr",
                ExternalId = index.ToString(),
                ExternalUserId = (index % 3 + 1).ToString(),
                Kind = isMovie ? MediaKind.Movie : MediaKind.Series,
                TmdbId = (10000 + index).ToString(),
                Seasons = isMovie ? [] : [1],
                Status = "available",
                RequestedAt = now.AddDays(-800)
            });
        }
        await store.WriteManyAsync(items);
        await store.WriteAsync(new Protection { Id = "demo-family-rule", Name = "Family favourites", CreatedBy = "demo", Rule = new MetadataRule { Genres = ["Family", "Animation"] } });
        await store.WriteAsync(new CommunitySnapshot
        {
            Id = "demo-wizarr-stats",
            ConnectionId = "demo-wizarr",
            Members = 3,
            Invitations = 12,
            AcceptedInvitations = 8,
            PendingInvitations = 3,
            ExpiredInvitations = 1,
            ExpiringMembers = 1,
            ObservedAt = now
        });
        await services.GetRequiredService<CatalogService>().ReconcileAsync();
    }
}
